using System;

namespace Reinforce.Training
{
    public sealed class SearchProgress
    {
        public const string RewardVersion = "search-center-progress-v2";
        public const int WindowSize = 20;
        public const int MinimumRounds = 40;
        public const int RequiredDamageRounds = 14;
        public const int RequiredArrivalRounds = 14;
        private readonly bool requireCapture, centerProgress;
        private readonly bool[] found, fired, captured, damaged;
        public int Tier { get; }
        public int Rounds { get; private set; }
        public int Found { get; private set; }
        public int Fired { get; private set; }
        public int Captured { get; private set; }
        public int Damaging { get; private set; }
        public int WindowRounds => Math.Min(Rounds, found.Length);
        public int LayoutCount => centerProgress
            ? Tier switch { 1 => 6, 2 => 12, _ => 16 }
            : Tier == 1 ? 6 : Tier == 2 ? 2 : 3;
        public bool CanAdvance => Tier < 3 && (centerProgress
            ? Rounds >= MinimumRounds && Damaging >= RequiredDamageRounds && Captured >= RequiredArrivalRounds
            : Rounds >= 10 && Found >= 7 && Fired >= 5 && (!requireCapture || Captured >= 7));

        public SearchProgress(int tier, bool captureRequired, bool centerProgress = false)
        {
            if (tier < 1 || tier > 3) throw new ArgumentOutOfRangeException(nameof(tier));
            if (centerProgress && !captureRequired) throw new ArgumentException("Search v2 requires its central flag.");
            Tier = tier;
            requireCapture = captureRequired;
            this.centerProgress = centerProgress;
            int size = centerProgress ? WindowSize : 10;
            found = new bool[size]; fired = new bool[size]; captured = new bool[size]; damaged = new bool[size];
        }

        public int SelectLayout(int seed, out bool swapped)
        {
            int start = centerProgress || Tier == 1 ? 0 : Tier == 2 ? 9 : 13;
            swapped = Rounds / LayoutCount % 2 == 1;
            return start + ((seed & 0xffff) + Rounds) % LayoutCount;
        }

        public void Record(bool recognized, bool shot, bool reachedFlag, bool dealtDamage = false)
        {
            int slot = Rounds++ % found.Length;
            if (found[slot]) Found--;
            if (fired[slot]) Fired--;
            if (captured[slot]) Captured--;
            if (damaged[slot]) Damaging--;
            found[slot] = recognized; fired[slot] = shot; captured[slot] = reachedFlag; damaged[slot] = dealtDamage;
            if (recognized) Found++;
            if (shot) Fired++;
            if (reachedFlag) Captured++;
            if (dealtDamage) Damaging++;
        }
    }
}
