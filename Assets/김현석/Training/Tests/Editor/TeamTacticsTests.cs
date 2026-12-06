using System;
using NUnit.Framework;

namespace Reinforce.Training.Tests
{
    public sealed class TeamTacticsTests
    {
        private static float[] Full() => new[] { 100f, 100f, 100f, 100f, 100f, 100f };

        [Test]
        public void OneDeathDoesNotEndThreeVersusThree()
        {
            var hp = Full(); hp[0] = 0;
            Assert.That(TeamTactics.Outcome(hp, Full(), 20), Is.EqualTo(TeamOutcome.Running));
            hp[1] = hp[2] = 0;
            Assert.That(TeamTactics.Outcome(hp, Full(), 20), Is.EqualTo(TeamOutcome.SecondWins));
        }

        [Test]
        public void SimultaneousEliminationAndTimeoutTieDraw()
        {
            Assert.That(TeamTactics.Outcome(new float[6], Full(), 12), Is.EqualTo(TeamOutcome.Draw));
            Assert.That(TeamTactics.Outcome(Full(), Full(), 300), Is.EqualTo(TeamOutcome.Draw));
        }

        [Test]
        public void TimeoutComparesLivingMembersThenNormalizedHealth()
        {
            Assert.That(TeamTactics.Outcome(new[] { 1f, 1f, 1f, 100f, 100f, 0f }, Full(), 300), Is.EqualTo(TeamOutcome.FirstWins));
            Assert.That(TeamTactics.Outcome(new[] { 90f, 100f, 100f, 100f, 100f, 100f }, Full(), 300), Is.EqualTo(TeamOutcome.SecondWins));
        }

        [Test]
        public void CombatDamageIsNormalizedAndDuplicateEventsAreIgnored()
        {
            var rewards = new TeamRewardLedger(1, Full(), 20, 20);
            Assert.That(rewards.Damage(1, 0, 3, "shot:1:1", 100), Is.True);
            Assert.That(rewards.Damage(1, 0, 3, "shot:1:1", 100), Is.False);
            Assert.That(rewards.Rewards[0], Is.EqualTo(0.1f).Within(0.00001));
            Assert.That(rewards.Rewards[1], Is.EqualTo(-0.1f).Within(0.00001));
            Assert.That(rewards.Damage(2, 0, 3, "late", 100), Is.False);
        }

        [Test]
        public void ZoneDamageNeverRewardsOpposingTeam()
        {
            var rewards = new TeamRewardLedger(1, Full(), 20, 20);
            rewards.Damage(1, -1, 0, "zone:1:1", 100, true);
            Assert.That(rewards.Rewards[0], Is.EqualTo(-0.1f).Within(0.00001));
            Assert.That(rewards.Rewards[1], Is.Zero);
        }

        [Test]
        public void ApproachCannotBeFarmedByBacktrackingOrThreeMembers()
        {
            var rewards = new TeamRewardLedger(1, Full(), 20, 0);
            rewards.Approach(0, 10); rewards.Approach(0, 20); rewards.Approach(0, 10);
            rewards.Approach(0, 0); rewards.Approach(0, 0); rewards.Approach(1, 0);
            Assert.That(rewards.Rewards[0], Is.EqualTo(0.03f).Within(0.00001));
            Assert.That(rewards.Rewards[1], Is.Zero);
        }

        [Test]
        public void RallyProgressStopsAfterAContactEvenIfTheEnemyIsLost()
        {
            var rewards = new TeamRewardLedger(1, Full(), 20, 20);
            rewards.Approach(0, 10);
            rewards.ObserveContact(0);
            rewards.Approach(0, 0);
            rewards.Approach(1, 10);
            Assert.That(rewards.ApproachReward[0], Is.EqualTo(0.015f).Within(0.00001));
            Assert.That(rewards.ApproachReward[1], Is.EqualTo(0.015f).Within(0.00001));
        }

        [Test]
        public void CombatDamageStopsRallyProgressForBothTeams()
        {
            var rewards = new TeamRewardLedger(1, Full(), 20, 20);
            rewards.Damage(1, 0, 3, "first combat damage", 20);
            rewards.Approach(0, 0);
            rewards.Approach(1, 0);
            Assert.That(rewards.ApproachReward, Is.EqualTo(new[] { 0f, 0f }));
        }

        [TestCase(0, false, 0.55f)]
        [TestCase(7, false, 0.55f)]
        [TestCase(8, false, 0.78f)]
        [TestCase(15, false, 0.78f)]
        [TestCase(16, false, 1f)]
        [TestCase(0, true, 1f)]
        public void TacticsSpawnDistanceGrowsWithoutChangingEvaluation(int rounds, bool evaluation, float scale)
        {
            Assert.That(TeamTactics.TacticsSpawnScale(rounds, evaluation), Is.EqualTo(scale));
        }

        [Test]
        public void TerminalRewardIsPaidOnceAndFreezesLedger()
        {
            var rewards = new TeamRewardLedger(1, Full(), 20, 20);
            rewards.Finish(TeamOutcome.FirstWins); rewards.Finish(TeamOutcome.FirstWins);
            Assert.That(rewards.Rewards, Is.EqualTo(new[] { 1f, -1f }));
            Assert.That(rewards.Damage(1, 0, 3, "late", 100), Is.False);
            rewards.Approach(0, 0);
            Assert.That(rewards.Rewards[0], Is.EqualTo(1));
        }

        [Test]
        public void ArenaLedgersAndAllySlotsAreIndependent()
        {
            var first = new TeamRewardLedger(1, Full(), 20, 20);
            var second = new TeamRewardLedger(1, Full(), 20, 20);
            first.Damage(1, 0, 3, "same-id", 10);
            Assert.That(second.Rewards, Is.EqualTo(new[] { 0f, 0f }));
            Assert.That(second.Damage(1, 0, 3, "same-id", 10), Is.True);
            for (int i = 0; i < 3; i++)
            { Assert.That(TeamTactics.Ally(i, 0), Is.Not.EqualTo(i)); Assert.That(TeamTactics.Ally(i, 0), Is.Not.EqualTo(TeamTactics.Ally(i, 1))); }
        }

        [Test]
        public void InvalidNumericInputsFailBeforeRewardsAreChanged()
        {
            Assert.Throws<ArgumentException>(() => TeamTactics.Outcome(new[] { float.NaN, 1f, 1f, 1f, 1f, 1f }, Full(), 1));
            var rewards = new TeamRewardLedger(1, Full(), 1, 1);
            Assert.Throws<ArgumentException>(() => rewards.Damage(1, 0, 3, "bad", float.PositiveInfinity));
        }
    }
}
