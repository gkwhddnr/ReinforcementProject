using System;
using System.Collections.Generic;

namespace Reinforce.Training
{
    public enum TeamLesson { Combat = 1, Tactics = 2, Zone = 3, SelfPlay = 4 }
    public enum TeamCommand { Autonomous, Rally, SupportFirst, SupportSecond, Retreat }
    public enum TeamOutcome { Running, FirstWins, SecondWins, Draw }
    public enum ZoneStartMode { Standard, Edge, Recovery }

    public static class TeamTactics
    {
        public const string Behavior = "SquadTactics";
        public const string Schema = "team-v1-65-5-zone-worker21";
        public const int Members = 3, Participants = 6, Observations = 65, Commands = 5;
        public const float DecisionSeconds = 0.5f, MatchSeconds = 300f, SupportMeters = 5f;
        public const float ArenaSpacing = 512f;
        public const int TacticsRevision = 3;
        public const int ZoneRevision = 3;
        public const float TacticsApproachLimit = 0.03f;
        public const float ZoneRetreatMargin = 6f;
        public const float ZoneExposurePerSecond = 0.01f, ZoneExposureLimit = 0.15f;

        public static float TacticsSpawnScale(int spawnPair, int cycle, bool evaluation)
        {
            return !evaluation && RotatingQuarter(spawnPair, cycle) ? 0.78f : 1f;
        }

        public static ZoneStartMode ZoneStart(int spawnPair, int cycle, bool evaluation, bool pressureEvaluation)
        {
            if (evaluation) return pressureEvaluation ? ZoneStartMode.Edge : ZoneStartMode.Standard;
            return ((spawnPair + cycle / 2) % 4) switch
            {
                0 => ZoneStartMode.Edge,
                1 => ZoneStartMode.Recovery,
                _ => ZoneStartMode.Standard
            };
        }

        // Keep the same variant across both side assignments before rotating the selected layouts.
        private static bool RotatingQuarter(int spawnPair, int cycle) => (spawnPair + cycle / 2) % 4 == 0;

        public static bool CanRetreatFromZone(float distanceSquared, float radius)
        {
            float safeRadius = Math.Max(0f, radius - ZoneRetreatMargin);
            return distanceSquared >= safeRadius * safeRadius;
        }

        public static bool IsSupport(TeamCommand command) =>
            command == TeamCommand.SupportFirst || command == TeamCommand.SupportSecond;

        public static bool YieldsToCombat(TeamLesson lesson, TeamCommand command) =>
            lesson >= TeamLesson.Tactics && (command == TeamCommand.Rally || IsSupport(command));

        public static int Ally(int member, int slot)
        {
            if (member < 0 || member >= Members || slot < 0 || slot >= 2)
                throw new ArgumentOutOfRangeException(nameof(member));
            return (member + slot + 1) % Members;
        }

        public static void RequireHealth(float[] health)
        {
            if (health == null || health.Length != Participants) throw new ArgumentException("Expected six health values.");
            foreach (float value in health)
                if (!float.IsFinite(value) || value < 0f) throw new ArgumentException("Health must be finite and nonnegative.");
        }

        public static TeamOutcome Outcome(float[] health, float[] maximumHealth, double seconds)
        {
            RequireHealth(health);
            RequireHealth(maximumHealth);
            if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
            int a = 0, b = 0;
            float ah = 0, bh = 0;
            for (int i = 0; i < Participants; i++)
            {
                if (maximumHealth[i] <= 0 || health[i] > maximumHealth[i]) throw new ArgumentException("Invalid maximum health.");
                if (i < Members) { if (health[i] > 0) a++; ah += health[i] / maximumHealth[i]; }
                else { if (health[i] > 0) b++; bh += health[i] / maximumHealth[i]; }
            }
            if (a == 0 && b == 0) return TeamOutcome.Draw;
            if (a == 0) return TeamOutcome.SecondWins;
            if (b == 0) return TeamOutcome.FirstWins;
            if (seconds + 0.00001 < MatchSeconds) return TeamOutcome.Running;
            if (a != b) return a > b ? TeamOutcome.FirstWins : TeamOutcome.SecondWins;
            if (Math.Abs(ah - bh) <= 0.00001f) return TeamOutcome.Draw;
            return ah > bh ? TeamOutcome.FirstWins : TeamOutcome.SecondWins;
        }
    }

    // Per arena and round: no static event/reward state is shared between the sixteen matches.
    public sealed class TeamRewardLedger
    {
        private readonly HashSet<string> events = new HashSet<string>();
        private readonly float[] initialGap = new float[2], bestGap = new float[2];
        private readonly float[] maximum = new float[6];
        private readonly float[] dealt = new float[2], received = new float[2];
        private readonly bool[] contact = new bool[2];
        public readonly float[] Rewards = new float[2];
        public readonly float[] CombatDamage = new float[2], ZoneDamage = new float[2];
        public readonly float[] ApproachReward = new float[2];
        public readonly float[] ZoneExposurePenalty = new float[2];
        public bool Finished { get; private set; }
        public int Episode { get; }

        public TeamRewardLedger(int episode, float[] maximumHealth, float firstGap, float secondGap)
        {
            if (episode < 1) throw new ArgumentOutOfRangeException(nameof(episode));
            TeamTactics.RequireHealth(maximumHealth);
            foreach (float h in maximumHealth) if (h <= 0) throw new ArgumentException("Maximum health must be positive.");
            if (!float.IsFinite(firstGap) || !float.IsFinite(secondGap) || firstGap < 0 || secondGap < 0)
                throw new ArgumentException("Invalid approach distance.");
            Episode = episode;
            Array.Copy(maximumHealth, maximum, 6);
            initialGap[0] = bestGap[0] = firstGap;
            initialGap[1] = bestGap[1] = secondGap;
        }

        public bool Damage(int episode, int shooter, int victim, string eventId, float applied, bool zone = false)
        {
            if (victim < 0 || victim >= 6 || (!zone && (shooter < 0 || shooter >= 6)))
                throw new ArgumentOutOfRangeException(nameof(victim));
            if (!float.IsFinite(applied) || applied < 0 || string.IsNullOrWhiteSpace(eventId))
                throw new ArgumentException("Damage needs a finite applied amount and stable event ID.");
            if (Finished || episode != Episode || applied == 0 || (!zone && shooter / 3 == victim / 3)) return false;
            if (!events.Add(eventId)) return false;
            int targetTeam = victim / 3;
            float targetMaximum = maximum[targetTeam * 3] + maximum[targetTeam * 3 + 1] + maximum[targetTeam * 3 + 2];
            float loss = Math.Min(0.3f - received[targetTeam], 0.3f * applied / targetMaximum);
            received[targetTeam] += loss;
            Rewards[targetTeam] -= loss;
            if (zone) ZoneDamage[targetTeam] += applied;
            else
            {
                int sourceTeam = shooter / 3;
                contact[sourceTeam] = contact[targetTeam] = true;
                float gain = Math.Min(0.3f - dealt[sourceTeam], 0.3f * applied / targetMaximum);
                dealt[sourceTeam] += gain;
                CombatDamage[sourceTeam] += applied;
                Rewards[sourceTeam] += gain;
            }
            return true;
        }

        public void ObserveContact(int team) => contact[team] = true;

        public void PenalizeZoneExposure(int team, float participantSeconds)
        {
            if (team < 0 || team > 1 || !float.IsFinite(participantSeconds) || participantSeconds < 0f)
                throw new ArgumentOutOfRangeException(nameof(participantSeconds));
            if (Finished || participantSeconds == 0f) return;
            float penalty = Math.Min(TeamTactics.ZoneExposureLimit - ZoneExposurePenalty[team],
                TeamTactics.ZoneExposurePerSecond * participantSeconds);
            ZoneExposurePenalty[team] += penalty;
            Rewards[team] -= penalty;
        }

        public void Approach(int team, float gap)
        {
            if (team < 0 || team > 1 || !float.IsFinite(gap) || gap < 0) throw new ArgumentOutOfRangeException(nameof(gap));
            if (Finished || contact[team] || gap >= bestGap[team] || initialGap[team] <= 0) return;
            float reward = TeamTactics.TacticsApproachLimit * (bestGap[team] - gap) / initialGap[team];
            bestGap[team] = gap;
            ApproachReward[team] += reward;
            Rewards[team] += reward;
        }

        public void Finish(TeamOutcome outcome)
        {
            if (outcome == TeamOutcome.Running) throw new ArgumentException("Cannot finish a running match.");
            if (Finished) return;
            Finished = true;
            if (outcome == TeamOutcome.Draw) return;
            float result = outcome == TeamOutcome.FirstWins ? 1f : -1f;
            Rewards[0] += result;
            Rewards[1] -= result;
        }
    }
}
