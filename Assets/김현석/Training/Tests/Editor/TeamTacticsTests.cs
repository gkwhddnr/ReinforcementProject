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
        public void ZoneExposureAppliesBeforeDamageAndHasItsOwnTeamCap()
        {
            var rewards = new TeamRewardLedger(1, Full(), 20, 20);
            rewards.PenalizeZoneExposure(0, 0);
            Assert.That(rewards.Rewards[0], Is.Zero);
            rewards.PenalizeZoneExposure(0, 2f);
            Assert.That(rewards.Rewards[0], Is.EqualTo(-0.02f).Within(0.00001f));
            Assert.That(rewards.ZoneDamage[0], Is.Zero);

            rewards.PenalizeZoneExposure(0, 100f);
            rewards.Damage(1, 3, 0, "combat", 100f);
            Assert.That(rewards.ZoneExposurePenalty[0], Is.EqualTo(0.15f).Within(0.00001f));
            Assert.That(rewards.Rewards[0], Is.EqualTo(-0.25f).Within(0.00001f));
            Assert.That(rewards.Rewards[1], Is.EqualTo(0.1f).Within(0.00001f));
            rewards.Finish(TeamOutcome.Draw);
            rewards.PenalizeZoneExposure(1, 10f);
            Assert.That(rewards.ZoneExposurePenalty[1], Is.Zero);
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

        [Test]
        public void TacticsMixesTwelveFullDistanceArenasAndFourMediumWhileRotatingLayouts()
        {
            var mediumByLayout = new int[16];
            for (int cycle = 0; cycle < 8; cycle += 2)
            {
                int medium = 0;
                for (int pair = 0; pair < 16; pair++)
                {
                    float scale = TeamTactics.TacticsSpawnScale(pair, cycle, false);
                    Assert.That(TeamTactics.TacticsSpawnScale(pair, cycle + 1, false), Is.EqualTo(scale));
                    Assert.That(TeamTactics.TacticsSpawnScale(pair, cycle, true), Is.EqualTo(1f));
                    if (scale == 0.78f) { medium++; mediumByLayout[pair]++; }
                    else Assert.That(scale, Is.EqualTo(1f));
                }
                Assert.That(medium, Is.EqualTo(4));
            }
            Assert.That(mediumByLayout, Is.All.EqualTo(1));
        }

        [TestCase(TeamLesson.Tactics, TeamCommand.Rally, true)]
        [TestCase(TeamLesson.Tactics, TeamCommand.SupportFirst, true)]
        [TestCase(TeamLesson.Tactics, TeamCommand.SupportSecond, true)]
        [TestCase(TeamLesson.Tactics, TeamCommand.Autonomous, false)]
        [TestCase(TeamLesson.Tactics, TeamCommand.Retreat, false)]
        [TestCase(TeamLesson.Combat, TeamCommand.SupportFirst, false)]
        [TestCase(TeamLesson.Zone, TeamCommand.Rally, true)]
        [TestCase(TeamLesson.Zone, TeamCommand.SupportFirst, true)]
        [TestCase(TeamLesson.Zone, TeamCommand.Retreat, false)]
        [TestCase(TeamLesson.SelfPlay, TeamCommand.SupportSecond, true)]
        public void ContactInterruptsRallyAndSupportButLeavesRetreatAvailable(TeamLesson lesson, TeamCommand command, bool expected)
        {
            Assert.That(TeamTactics.YieldsToCombat(lesson, command), Is.EqualTo(expected));
        }

        [TestCase(40f, 50f, false)]
        [TestCase(44f, 50f, true)]
        [TestCase(50f, 50f, true)]
        [TestCase(58f, 50f, true)]
        public void RetreatIsAvailableAtTheBoundaryAndOutside(float distance, float radius, bool expected)
        {
            Assert.That(TeamTactics.CanRetreatFromZone(distance * distance, radius), Is.EqualTo(expected));
        }

        [Test]
        public void ZoneStartMixesEightStandardFourEdgeAndFourRecoveryLayouts()
        {
            var recoveryByLayout = new int[16];
            for (int cycle = 0; cycle < 8; cycle += 2)
            {
                var counts = new int[3];
                for (int pair = 0; pair < 16; pair++)
                {
                    ZoneStartMode mode = TeamTactics.ZoneStart(pair, cycle, false, false);
                    Assert.That(TeamTactics.ZoneStart(pair, cycle + 1, false, false), Is.EqualTo(mode));
                    Assert.That(TeamTactics.ZoneStart(pair, cycle, true, false), Is.EqualTo(ZoneStartMode.Standard));
                    Assert.That(TeamTactics.ZoneStart(pair, cycle, true, true), Is.EqualTo(ZoneStartMode.Edge));
                    counts[(int)mode]++;
                    if (mode == ZoneStartMode.Recovery) recoveryByLayout[pair]++;
                }
                Assert.That(counts, Is.EqualTo(new[] { 8, 4, 4 }));
            }
            Assert.That(recoveryByLayout, Is.All.EqualTo(1));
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
