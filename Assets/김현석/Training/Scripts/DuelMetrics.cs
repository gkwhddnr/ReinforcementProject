using System;
using UnityEngine;

namespace Reinforce.Training
{
    [Serializable]
    public sealed class PlayerRoundMetrics
    {
        public int actorId, shots, actualHits, engagements, coverEngagements;
        public float damageDealt, damageReceived, survivalSeconds, firstEngagementSeconds = -1f;
        public float bonus;
        public float firstDamageReward;
        public float recognitionReward;
        public float zoneDamageReceived, zonePenalty;
        public double outsideZoneSeconds;
        public bool killedByZone;
        public CapturePointPlayer capture;
        public int fireRequests;
        public double targetSeconds, longestTargetSeconds, fireHeldSeconds, fireWithTargetSeconds;
        private double tracking;
        private bool firing;

        public void ObserveInput(bool target, bool fire, double dt)
        {
            tracking = target ? tracking + dt : 0;
            longestTargetSeconds = Math.Max(longestTargetSeconds, tracking);
            if (target) targetSeconds += dt;
            if (fire && !firing) fireRequests++;
            if (fire) fireHeldSeconds += dt;
            if (fire && target) fireWithTargetSeconds += dt;
            firing = fire;
        }
        public bool aliveAtEnd;
    }

    public sealed class DuelMetrics
    {
        public readonly PlayerRoundMetrics[] Players = { new PlayerRoundMetrics(), new PlayerRoundMetrics() };
        private readonly bool[] coverRecognized = new bool[2];
        private readonly double[] coveredSince = { -1d, -1d };
        private readonly double[] lastSample = { -1d, -1d };
        private bool engaged;
        private double lastCombat;
        private int episodeId;

        public void Begin(int id, int firstActor, int secondActor)
        {
            episodeId = id;
            Players[0] = new PlayerRoundMetrics { actorId = firstActor, aliveAtEnd = true };
            Players[1] = new PlayerRoundMetrics { actorId = secondActor, aliveAtEnd = true };
            CloseEngagement();
        }

        public void Record(ShotSample shot, float gapSeconds)
        {
            if (shot.EpisodeId != episodeId) return;
            int shooter = shot.ShooterId == Players[0].actorId ? 0 : shot.ShooterId == Players[1].actorId ? 1 : -1;
            if (shooter < 0) return;
            int other = 1 - shooter;
            Players[shooter].shots++;
            if (shot.HitActorId == Players[other].actorId)
            {
                Players[shooter].actualHits++;
                Players[shooter].damageDealt += shot.AppliedDamage;
                Players[other].damageReceived += shot.AppliedDamage;
            }
            if (shot.TargetId != Players[other].actorId && shot.HitActorId != Players[other].actorId) return;
            if (engaged && shot.Time - lastCombat >= gapSeconds) CloseEngagement();
            if (!engaged)
            {
                engaged = true;
                foreach (var player in Players)
                {
                    player.engagements++;
                    if (player.firstEngagementSeconds < 0f) player.firstEngagementSeconds = (float)shot.Time;
                }
            }
            lastCombat = shot.Time;
        }

        public void SampleCover(int player, double time, bool blocked, LearningSettings settings)
        {
            if (!engaged || time - lastCombat >= settings.engagementGapSeconds)
            {
                CloseEngagement();
                return;
            }
            // A missing sample breaks continuity rather than granting unobserved cover time.
            if (!blocked || (lastSample[player] >= 0d && time - lastSample[player] > settings.coverSampleSeconds * 1.5d))
                coveredSince[player] = -1d;
            lastSample[player] = time;
            if (!blocked) return;
            if (coveredSince[player] < 0d) coveredSince[player] = time;
            if (!coverRecognized[player] && time - coveredSince[player] + 0.00001d >= settings.coverHoldSeconds)
            {
                coverRecognized[player] = true;
                Players[player].coverEngagements++;
            }
        }

        public void ObserveLife(float time, bool firstAlive, bool secondAlive)
        {
            for (int i = 0; i < 2; i++)
            {
                if (Players[i].aliveAtEnd) Players[i].survivalSeconds = Mathf.Min(time, DuelEpisode.TimeLimitSeconds);
                Players[i].aliveAtEnd = i == 0 ? firstAlive : secondAlive;
            }
        }

        public float CalculateBonus(int player, float ownMaxHealth, float opponentMaxHealth, LearningSettings settings, bool combat = false, bool search = false)
        {
            if (!(ownMaxHealth > 0f) || !(opponentMaxHealth > 0f)) throw new ArgumentOutOfRangeException(nameof(ownMaxHealth));
            var p = Players[player];
            p.bonus = !settings.enableBonuses ? 0f :
                settings.damageDealtWeight * Mathf.Clamp01(p.damageDealt / opponentMaxHealth) +
                settings.damageReceivedWeight * Mathf.Clamp01(p.damageReceived / ownMaxHealth) +
                (search ? (p.engagements == 0 ? settings.noEngagementPenalty : 0f) :
                combat ? (p.damageDealt > 0 ? 0f : -0.10f) :
                settings.survivalWeight * Mathf.Clamp01(p.survivalSeconds / DuelEpisode.TimeLimitSeconds) +
                (p.engagements == 0 ? settings.noEngagementPenalty : settings.firstEngagementWeight *
                    Mathf.Clamp01(1f - p.firstEngagementSeconds / DuelEpisode.TimeLimitSeconds)));
            return p.bonus;
        }

        private void CloseEngagement()
        {
            engaged = false;
            for (int i = 0; i < 2; i++)
            {
                coveredSince[i] = lastSample[i] = -1d;
                coverRecognized[i] = false;
            }
        }
    }
}
