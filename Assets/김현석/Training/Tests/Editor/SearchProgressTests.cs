using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Reinforce.Training.Tests
{
    public sealed class SearchProgressTests
    {
        [Test]
        public void BalancedTiersVisitEveryTrainingPairFromBothSidesWithoutHeldOutPairs()
        {
            foreach (int tier in new[] { 1, 2, 3 })
            foreach (int seed in new[] { 0, 42, -1 })
            {
                var progress = new SearchProgress(tier, true, true);
                var visits = new HashSet<(int, bool)>();
                int count = tier == 1 ? 6 : tier == 2 ? 12 : 16;
                for (int i = 0; i < 2 * count; i++)
                {
                    int layout = progress.SelectLayout(seed, out bool swapped);
                    Assert.That(layout, Is.InRange(0, count - 1));
                    Assert.IsTrue(visits.Add((layout, swapped)));
                    progress.Record(false, false, false);
                }
                Assert.AreEqual(2 * count, visits.Count);
            }
        }

        [Test]
        public void PromotionNeedsFortyRoundsAndRecentActualDamageAndArrival()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new SearchProgress(4, true, true));
            Assert.Throws<ArgumentException>(() => new SearchProgress(1, false, true));
            var progress = new SearchProgress(1, true, true);
            for (int i = 0; i < 39; i++) progress.Record(true, true, true, true);
            Assert.IsFalse(progress.CanAdvance);
            progress.Record(true, true, true, true);
            Assert.IsTrue(progress.CanAdvance);
            for (int i = 0; i < 6; i++) progress.Record(true, true, false, false);
            Assert.AreEqual(14, progress.Damaging);
            Assert.AreEqual(14, progress.Captured);
            Assert.IsTrue(progress.CanAdvance);
            progress.Record(true, true, false, false);
            Assert.IsFalse(progress.CanAdvance);
            var shotsOnly = new SearchProgress(1, true, true);
            var damageOnly = new SearchProgress(1, true, true);
            var finalTier = new SearchProgress(3, true, true);
            for (int i = 0; i < 40; i++)
            {
                shotsOnly.Record(true, true, true, false);
                damageOnly.Record(true, true, false, true);
                finalTier.Record(true, true, true, true);
            }
            Assert.IsFalse(shotsOnly.CanAdvance);
            Assert.IsFalse(damageOnly.CanAdvance);
            Assert.IsFalse(finalTier.CanAdvance);
        }

        [Test]
        public void LegacyAndZoneKeepTheirExistingWindowAndLayouts()
        {
            var progress = new SearchProgress(1, true);
            for (int i = 0; i < 10; i++) progress.Record(i < 7, i < 5, i < 7);
            Assert.IsTrue(progress.CanAdvance);
            Assert.AreEqual(10, progress.WindowRounds);
            foreach (int tier in new[] { 2, 3 })
            {
                progress = new SearchProgress(tier, true);
                for (int i = 0; i < 12; i++)
                {
                    int layout = progress.SelectLayout(42, out bool swapped);
                    int expected = tier == 2 ? 9 + (42 + i) % 2 : 13 + (42 + i) % 3;
                    Assert.AreEqual(expected, layout);
                    Assert.AreEqual(i / (tier == 2 ? 2 : 3) % 2 == 1, swapped);
                    progress.Record(false, false, false);
                }
            }
        }
    }
}
