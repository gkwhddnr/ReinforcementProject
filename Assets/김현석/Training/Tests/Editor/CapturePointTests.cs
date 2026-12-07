using System;
using NUnit.Framework;

namespace Reinforce.Training.Tests
{
    public sealed class CapturePointTests
    {
        [Test]
        public void TeamCapturePausesDuringContestAndOwnerStaysUntilTakeover()
        {
            var capture = new TeamCaptureControl();
            capture.Step(true, false, 8f);
            capture.Step(true, true, 30f);
            Assert.IsTrue(capture.Contested);
            Assert.AreEqual(1, capture.CapturingTeam);
            Assert.AreEqual(12d, capture.SecondsRemaining);

            capture.Step(true, false, 12f);
            Assert.AreEqual(1, capture.OwnerTeam);
            Assert.AreEqual(0, capture.CapturingTeam);
            capture.Step(false, false, 1f);
            capture.Step(false, true, 19f);
            Assert.AreEqual(1, capture.OwnerTeam);
            Assert.AreEqual(2, capture.CapturingTeam);
            capture.Step(false, true, 1f);
            Assert.AreEqual(2, capture.OwnerTeam);
        }

        [Test]
        public void TeamCaptureDiscardsAbandonedProgressAndResetsBetweenRounds()
        {
            var capture = new TeamCaptureControl();
            capture.Step(true, false, 10f);
            capture.Step(false, true, 1f);
            Assert.AreEqual(19d, capture.SecondsRemaining);
            capture.Step(false, false, 1f);
            Assert.AreEqual(0, capture.CapturingTeam);
            Assert.AreEqual(20d, capture.SecondsRemaining);

            capture.Step(true, false, 20f);
            capture.Step(true, true, 1f);
            capture.Reset();
            Assert.AreEqual(0, capture.OwnerTeam);
            Assert.AreEqual(0, capture.CapturingTeam);
            Assert.AreEqual(20d, capture.SecondsRemaining);
            Assert.IsFalse(capture.Contested);
        }

        [Test]
        public void TeamCaptureAwardsOnePointPerSecondAndWinsAtExactlyOneHundred()
        {
            var capture = new TeamCaptureControl();
            capture.Step(true, false, 20f);
            Assert.AreEqual(0, capture.PointsA);
            for (int i = 0; i < 4999; i++) capture.Step(false, false, 0.02f);
            Assert.AreEqual(99, capture.PointsA);
            Assert.AreEqual(TeamOutcome.Running, capture.ScoreOutcome);
            capture.Step(true, true, 0.02f);
            Assert.AreEqual(100, capture.PointsA);
            Assert.AreEqual(TeamOutcome.FirstWins, capture.ScoreOutcome);
            capture.Step(false, true, 30f);
            Assert.AreEqual(0, capture.PointsB);

            capture.Reset();
            Assert.AreEqual(0, capture.PointsA);
            Assert.AreEqual(TeamOutcome.Running, capture.ScoreOutcome);
        }

        [Test]
        public void TeamCaptureContinuesScoringForTheOwnerUntilTakeover()
        {
            var capture = new TeamCaptureControl();
            capture.Step(true, false, 20f);
            capture.Step(true, true, 7f);
            capture.Step(false, true, 20f);
            Assert.AreEqual(27, capture.PointsA);
            Assert.AreEqual(0, capture.PointsB);
            Assert.AreEqual(2, capture.OwnerTeam);
            capture.Step(false, false, 100f);
            Assert.AreEqual(27, capture.PointsA);
            Assert.AreEqual(100, capture.PointsB);
            Assert.AreEqual(TeamOutcome.SecondWins, capture.ScoreOutcome);
        }

        [Test]
        public void ApproachAndReentryCannotFarmRewardAndTotalIsCapped()
        {
            var round = new CapturePointRound(50f, 60f);
            Assert.AreEqual(0.05f, round.Step(30f, 60f, true, true, 1f, 1f, true).First, 0.000001f);
            Assert.AreEqual(0f, round.Step(50f, 60f, true, true, 1f, 2f, true).First);
            Assert.AreEqual(0f, round.Step(30f, 60f, true, true, 1f, 3f, true).First);
            round.Step(10f, 60f, true, true, 1f, 4f, true);
            Assert.AreEqual(4f, round.Players[0].firstEntrySeconds);
            Assert.AreEqual(0.1f, round.Players[0].entryReward);
            round.Step(11f, 60f, true, true, 1f, 5f, true);
            round.Step(10f, 60f, true, true, 30f, 35f, true);
            Assert.AreEqual(4f, round.Players[0].firstEntrySeconds);
            Assert.AreEqual(0.4f, round.Players[0].reward, 0.000001f);
            Assert.AreEqual(0f, round.Step(0f, 60f, true, true, 100f, 135f, true).First, 0.000001f);
        }

        [Test]
        public void ContestStopsBothHoldRewardsAndDeadPlayersCannotOccupy()
        {
            var round = new CapturePointRound(20f, 20f);
            var step = round.Step(5f, 5f, true, true, 5f, 5f, true);
            Assert.AreEqual(0.2f, step.First, 0.000001f);
            Assert.AreEqual(0.2f, step.Second, 0.000001f);
            Assert.AreEqual(0f, round.Players[0].holdReward);
            Assert.AreEqual(5d, round.Players[1].contestedSeconds);
            step = round.Step(5f, 5f, true, false, 1f, 6f, true);
            Assert.AreEqual(0.01f, step.First, 0.000001f);
            Assert.AreEqual(0f, step.Second);
            Assert.AreEqual(1d, round.Players[0].soloSeconds);
            Assert.AreEqual(5d, round.Players[1].insideSeconds);
        }

        [Test]
        public void DisabledRewardsStillRecordOccupancyAndNewRoundsResetEverything()
        {
            var round = new CapturePointRound(20f, 20f);
            var step = round.Step(0f, 20f, true, true, 30f, 30f, false);
            Assert.AreEqual(0f, step.First);
            Assert.AreEqual(0f, round.Players[0].reward);
            Assert.AreEqual(30d, round.Players[0].insideSeconds);
            Assert.AreEqual(30f, round.Players[0].firstEntrySeconds);
            round = new CapturePointRound(20f, 20f);
            Assert.AreEqual(-1f, round.Players[0].firstEntrySeconds);
            Assert.AreEqual(0d, round.Players[0].insideSeconds);
            Assert.AreEqual(0.21f, round.Step(0f, 20f, true, true, 1f, 1f, true).First, 0.000001f);
        }

        [Test]
        public void StartingInsideIsRecordedWithoutApproachReward()
        {
            var round = new CapturePointRound(5f, 20f);
            Assert.IsTrue(round.Players[0].startedInside);
            Assert.IsFalse(round.Players[1].startedInside);
            round.Step(0f, 20f, true, true, 1f, 1f, true);
            Assert.AreEqual(0f, round.Players[0].approachReward);
            Assert.AreEqual(0.11f, round.Players[0].reward, 0.000001f);
        }

        [Test]
        public void NavigationLessonRequiresArrivalAndFailsAtTimeoutOrDeath()
        {
            Assert.AreEqual(DuelOutcome.None, CapturePointRound.NavigationOutcome(true, false, 59));
            Assert.AreEqual(DuelOutcome.FirstWins, CapturePointRound.NavigationOutcome(true, true, 2));
            Assert.AreEqual(DuelOutcome.FirstWins, CapturePointRound.NavigationOutcome(true, true, 60));
            Assert.AreEqual(DuelOutcome.SecondWins, CapturePointRound.NavigationOutcome(true, false, 60));
            Assert.AreEqual(DuelOutcome.SecondWins, CapturePointRound.NavigationOutcome(true, true, 61));
            Assert.AreEqual(DuelOutcome.SecondWins, CapturePointRound.NavigationOutcome(false, true, 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => CapturePointRound.NavigationOutcome(true, false, double.NaN));
        }

        [Test]
        public void FlatNavigationRewardsProgressAndPenalizesBacktrackingAndWaiting()
        {
            var round = new CapturePointRound(12f, 60f, true);
            Assert.AreEqual(0.248f, round.Step(11f, 60f, true, false, 1f, 1f, true).First, 0.000001f);
            Assert.AreEqual(-0.252f, round.Step(12f, 60f, true, false, 1f, 2f, true).First, 0.000001f);
            Assert.AreEqual(-0.002f, round.Step(12f, 60f, true, false, 1f, 3f, true).First, 0.000001f);
            Assert.AreEqual(-0.006f, round.Players[0].reward, 0.000001f);
            Assert.AreEqual(12f, round.Players[0].initialDistance);
            Assert.AreEqual(11f, round.Players[0].closestDistance);
            Assert.AreEqual(12f, round.Players[0].finalDistance);
            round.Step(10.5f, 60f, true, false, 1f, 4f, true);
            Assert.AreEqual(0.375f, round.Players[0].approachReward);
            Assert.AreEqual(-1f, round.Players[0].firstEntrySeconds);
            round.Step(10f, 60f, true, false, 1f, 5f, true);
            Assert.AreEqual(0.5f, round.Players[0].approachReward);
            Assert.AreEqual(5f, round.Players[0].firstEntrySeconds);
            var failure = new CapturePointRound(40f, 60f, true);
            failure.Step(10.1f, 60f, true, false, 60f, 60f, true);
            Assert.Less(failure.Players[0].reward - 1f, 0f);
        }

        [Test]
        public void FlatNavigationDisabledRewardsOnlyRecordDistancesAndArrival()
        {
            var round = new CapturePointRound(40f, 60f, true);
            Assert.AreEqual(0f, round.Step(10f, 60f, true, false, 1f, 1f, false).First);
            Assert.AreEqual(10f, round.Players[0].closestDistance);
            Assert.AreEqual(0f, round.Players[0].timePenalty);
            Assert.AreEqual(1f, round.Players[0].firstEntrySeconds);
        }

        [Test]
        public void FlatCurriculumRequiresSuccessBeforeIncreasingDistanceAndHeadingDifficulty()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new FlatCaptureProgress(0));
            var progress = new FlatCaptureProgress(1);
            Assert.AreEqual(12f, progress.SpawnRadius);
            Assert.AreEqual(0f, progress.YawOffset);
            for (int i = 0; i < 20; i++) Assert.IsFalse(progress.Record(i < 15));
            Assert.AreEqual(1, progress.Tier);
            for (int i = 0; i < 15; i++) Assert.IsFalse(progress.Record(true));
            Assert.IsTrue(progress.Record(true));
            Assert.AreEqual(2, progress.Tier);
            Assert.AreEqual(16f, progress.SpawnRadius);
            Assert.AreEqual(0, progress.WindowRounds);
            Assert.AreEqual(0, progress.Successes);
            for (int i = 0; i < 20; i++) progress.Record(true);
            Assert.AreEqual(3, progress.Tier);
            Assert.AreEqual(25f, progress.SpawnRadius);
            for (int i = 0; i < 20; i++) progress.Record(true);
            Assert.AreEqual(4, progress.Tier);
            var radii = new System.Collections.Generic.HashSet<float>();
            var headings = new System.Collections.Generic.HashSet<float>();
            for (int i = 0; i < 128; i++)
            {
                radii.Add(progress.SpawnRadius);
                headings.Add(progress.YawOffset);
                Assert.IsFalse(progress.Record(true));
            }
            CollectionAssert.AreEquivalent(new[] { 20f, 30f, 35f, 40f }, radii);
            CollectionAssert.AreEquivalent(new[] { 0f, 90f, 180f, 270f }, headings);
        }

        [Test]
        public void SearchApproachPenalizesBacktrackingAndPausesDuringCombat()
        {
            var round = new CapturePointRound(30f, 60f, searchNavigation: true);
            Assert.AreEqual(0.248f, round.Step(20f, 60f, true, false, 1f, 1f, true).First, 0.000001f);
            Assert.AreEqual(-0.102f, round.Step(24f, 60f, true, false, 1f, 2f, true).First, 0.000001f);
            Assert.AreEqual(0f, round.Step(30f, 60f, true, false, 1f, 3f, true, firstHasTarget: true).First);
            Assert.AreEqual(-0.004f, round.Players[0].timePenalty, 0.000001f);
            Assert.AreEqual(-0.002f, round.Step(30f, 60f, true, false, 1f, 4f, true).First, 0.000001f);
            Assert.AreEqual(0.248f, round.Step(20f, 60f, true, false, 1f, 5f, true).First, 0.000001f);
        }

        [Test]
        public void SearchApproachHasABudgetAndDisabledRewardsRemainZero()
        {
            Assert.Throws<ArgumentException>(() => new CapturePointRound(30f, 60f, true, true));
            var round = new CapturePointRound(30f, 60f, searchNavigation: true);
            for (int i = 0; i < 20; i++)
            {
                round.Step(20f, 60f, true, false, 1f, 2 * i + 1, true);
                round.Step(30f, 60f, true, false, 1f, 2 * i + 2, true, firstHasTarget: true);
            }
            Assert.AreEqual(0.5f, round.Players[0].approachReward);
            var disabled = new CapturePointRound(30f, 60f, searchNavigation: true);
            Assert.AreEqual(0f, disabled.Step(20f, 60f, true, false, 1f, 1f, false).First);
            Assert.AreEqual(0f, disabled.Players[0].timePenalty);
            Assert.AreEqual(20f, disabled.Players[0].closestDistance);
        }

        [Test]
        public void SearchArrivalRequiresStartingOutsideAndOtherPlayerKeepsOwnTargetGate()
        {
            var inside = new CapturePointRound(5f, 60f, searchNavigation: true);
            inside.Step(5f, 60f, true, false, 1f, 1f, true);
            Assert.IsFalse(inside.Players[0].ReachedFromOutside);
            Assert.AreEqual(0f, inside.Players[0].entryReward);
            Assert.AreEqual(0f, inside.Players[0].timePenalty);
            var round = new CapturePointRound(30f, 30f, searchNavigation: true);
            var step = round.Step(20f, 20f, true, true, 1f, 1f, true, firstHasTarget: true);
            Assert.AreEqual(0f, step.First);
            Assert.AreEqual(0.248f, step.Second, 0.000001f);
            round.Step(10f, 20f, true, true, 1f, 2f, true);
            Assert.IsTrue(round.Players[0].ReachedFromOutside);
            Assert.AreEqual(0.1f, round.Players[0].entryReward);
        }

        [Test]
        public void InvalidInputsAreRejectedBeforeEitherPlayerChanges()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new CapturePointRound(float.NaN, 20f));
            var round = new CapturePointRound(20f, 20f);
            Assert.Throws<ArgumentOutOfRangeException>(() => round.Step(0f, float.PositiveInfinity, true, true, 1f, 1f, true));
            Assert.Throws<ArgumentOutOfRangeException>(() => round.Step(0f, 20f, true, true, 0f, 1f, true));
            Assert.AreEqual(-1f, round.Players[0].firstEntrySeconds);
            Assert.AreEqual(0f, round.Players[0].reward);
        }
    }
}
