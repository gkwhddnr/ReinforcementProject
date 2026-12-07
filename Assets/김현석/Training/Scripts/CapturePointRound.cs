using System;

namespace Reinforce.Training
{
    [Serializable]
    public sealed class CapturePointPlayer
    {
        public bool startedInside;
        public float firstEntrySeconds = -1f;
        public double insideSeconds, contestedSeconds, soloSeconds;
        public float approachReward, entryReward, holdReward, reward;
        public float initialDistance, closestDistance, finalDistance, timePenalty;
        public bool ReachedFromOutside => !startedInside && firstEntrySeconds >= 0f;
    }

    public sealed class CapturePointRound
    {
        public const float Radius = 10f;
        public const float ApproachLimit = 0.1f;
        public const float EntryReward = 0.1f;
        public const float HoldLimit = 0.2f;
        public const float HoldPerSecond = 0.01f;
        public const float NavigationTimeLimit = 60f;
        public const float NavigationApproachLimit = 0.5f;
        public const float NavigationTimeCostPerSecond = 0.002f;
        public readonly CapturePointPlayer[] Players = { new CapturePointPlayer(), new CapturePointPlayer() };
        private readonly float[] initialGap, bestGap;
        private readonly bool denseNavigation;
        private readonly bool searchNavigation;
        private readonly float[] previousGap;

        public CapturePointRound(float firstDistance, float secondDistance, bool denseNavigation = false, bool searchNavigation = false)
        {
            ValidateDistance(firstDistance);
            ValidateDistance(secondDistance);
            if (denseNavigation && searchNavigation) throw new ArgumentException("Choose flat navigation or Search navigation rewards.");
            initialGap = new[] { Math.Max(0f, firstDistance - Radius), Math.Max(0f, secondDistance - Radius) };
            bestGap = (float[])initialGap.Clone();
            this.denseNavigation = denseNavigation;
            this.searchNavigation = searchNavigation;
            previousGap = (float[])initialGap.Clone();
            Players[0].initialDistance = Players[0].closestDistance = Players[0].finalDistance = firstDistance;
            Players[1].initialDistance = Players[1].closestDistance = Players[1].finalDistance = secondDistance;
            Players[0].startedInside = firstDistance <= Radius;
            Players[1].startedInside = secondDistance <= Radius;
        }

        public (float First, float Second) Step(float firstDistance, float secondDistance,
            bool firstAlive, bool secondAlive, float dt, float time, bool rewardsEnabled,
            bool firstHasTarget = false, bool secondHasTarget = false)
        {
            ValidateDistance(firstDistance);
            ValidateDistance(secondDistance);
            if (!float.IsFinite(dt) || dt <= 0f || !float.IsFinite(time) || time < 0f)
                throw new ArgumentOutOfRangeException(nameof(dt));
            bool firstInside = firstAlive && firstDistance <= Radius;
            bool secondInside = secondAlive && secondDistance <= Radius;
            return (Observe(0, firstDistance, firstAlive, firstInside, secondInside, dt, time, rewardsEnabled, firstHasTarget),
                Observe(1, secondDistance, secondAlive, secondInside, firstInside, dt, time, rewardsEnabled, secondHasTarget));
        }

        private float Observe(int index, float distance, bool alive, bool inside, bool opponentInside,
            float dt, float time, bool rewardsEnabled, bool hasTarget)
        {
            if (!alive) return 0f;
            var player = Players[index];
            float previous = player.reward;
            float gap = Math.Max(0f, distance - Radius);
            player.finalDistance = distance;
            player.closestDistance = Math.Min(player.closestDistance, distance);
            if (searchNavigation)
            {
                if (rewardsEnabled && !hasTarget)
                {
                    if (initialGap[index] > 0f)
                    {
                        float delta = NavigationApproachLimit *
                            (Math.Min(previousGap[index], initialGap[index]) - Math.Min(gap, initialGap[index])) / initialGap[index];
                        // Paused combat movement cannot create an unlimited approach reward budget.
                        player.approachReward = Math.Clamp(player.approachReward + delta, -NavigationApproachLimit, NavigationApproachLimit);
                    }
                    if (!inside) player.timePenalty -= NavigationTimeCostPerSecond * dt;
                }
                // Refresh even during combat, so losing a target cannot bank earlier movement rewards.
                previousGap[index] = gap;
            }
            if (denseNavigation && rewardsEnabled)
            {
                // Signed distance progress cancels backtracking; a round trip cannot earn reward.
                if (initialGap[index] > 0f)
                    player.approachReward = NavigationApproachLimit * (1f - Math.Min(gap, initialGap[index]) / initialGap[index]);
                player.timePenalty -= NavigationTimeCostPerSecond * dt;
            }
            // Only a new closest distance earns approach reward; circling cannot farm it.
            if (gap < bestGap[index])
            {
                bestGap[index] = gap;
                if (!denseNavigation && !searchNavigation && rewardsEnabled && initialGap[index] > 0f)
                    player.approachReward = ApproachLimit * (1f - gap / initialGap[index]);
            }
            if (inside)
            {
                player.insideSeconds += dt;
                if (player.firstEntrySeconds < 0f)
                {
                    player.firstEntrySeconds = time;
                    if (rewardsEnabled && (!searchNavigation || !player.startedInside)) player.entryReward = EntryReward;
                }
                if (opponentInside) player.contestedSeconds += dt;
                else
                {
                    player.soloSeconds += dt;
                    if (rewardsEnabled) player.holdReward = Math.Min(HoldLimit, player.holdReward + HoldPerSecond * dt);
                }
            }
            player.reward = player.approachReward + player.entryReward + player.holdReward + player.timePenalty;
            return player.reward - previous;
        }

        private static void ValidateDistance(float distance)
        {
            if (!float.IsFinite(distance) || distance < 0f)
                throw new ArgumentOutOfRangeException(nameof(distance));
        }

        public static DuelOutcome NavigationOutcome(bool alive, bool reachedFlag, double elapsed)
        {
            if (!double.IsFinite(elapsed) || elapsed < 0d) throw new ArgumentOutOfRangeException(nameof(elapsed));
            if (!alive || elapsed > NavigationTimeLimit + 0.00001d) return DuelOutcome.SecondWins;
            if (reachedFlag) return DuelOutcome.FirstWins;
            return elapsed + 0.00001d >= NavigationTimeLimit ? DuelOutcome.SecondWins : DuelOutcome.None;
        }
    }

    public sealed class TeamCaptureControl
    {
        public const float HoldSeconds = CapturePointRound.HoldLimit / CapturePointRound.HoldPerSecond;
        public const int WinningScore = 100;
        private const double TimeTolerance = 0.00001d;
        private double heldSeconds;
        private double scoreA, scoreB;

        public int OwnerTeam { get; private set; }
        public int CapturingTeam { get; private set; }
        public bool Contested { get; private set; }
        public double SecondsRemaining => Math.Max(0d, HoldSeconds - heldSeconds);
        public int PointsA => WholePoints(scoreA);
        public int PointsB => WholePoints(scoreB);
        public TeamOutcome ScoreOutcome => PointsA == WinningScore ? TeamOutcome.FirstWins :
            PointsB == WinningScore ? TeamOutcome.SecondWins : TeamOutcome.Running;

        public void Reset()
        {
            OwnerTeam = CapturingTeam = 0;
            Contested = false;
            scoreA = scoreB = 0d;
            heldSeconds = 0d;
        }

        public void Step(bool teamAInside, bool teamBInside, float dt)
        {
            if (!float.IsFinite(dt) || dt <= 0f) throw new ArgumentOutOfRangeException(nameof(dt));
            if (ScoreOutcome != TeamOutcome.Running) return;
            if (OwnerTeam == 1) scoreA += dt;
            else if (OwnerTeam == 2) scoreB += dt;
            if (ScoreOutcome != TeamOutcome.Running) return;

            Contested = teamAInside && teamBInside;
            if (Contested) return;

            int soleTeam = teamAInside ? 1 : teamBInside ? 2 : 0;
            int nextTeam = soleTeam == OwnerTeam ? 0 : soleTeam;
            if (nextTeam != CapturingTeam) heldSeconds = 0d;
            CapturingTeam = nextTeam;
            if (CapturingTeam == 0) return;

            heldSeconds += dt;
            if (SecondsRemaining > TimeTolerance) return;
            OwnerTeam = CapturingTeam;
            CapturingTeam = 0;
            heldSeconds = 0d;
        }

        private static int WholePoints(double time) => (int)Math.Min(WinningScore, Math.Floor(time + TimeTolerance));
    }
}
