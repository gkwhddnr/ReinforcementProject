using System;
using NUnit.Framework;

namespace Reinforce.Training.Tests
{
    public sealed class CapturePointTests
    {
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
