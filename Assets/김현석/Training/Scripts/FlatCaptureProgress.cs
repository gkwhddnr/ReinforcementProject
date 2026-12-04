using System;

namespace Reinforce.Training
{
    public sealed class FlatCaptureProgress
    {
        public const int WindowSize = 20;
        public const int RequiredSuccesses = 16;
        public const string RewardVersion = "flat-capture-navigation-v2";
        private readonly bool[] window = new bool[WindowSize];
        public int Tier { get; private set; }
        public int Rounds { get; private set; }
        public int Successes { get; private set; }
        public int WindowRounds => Math.Min(Rounds, WindowSize);
        public float SpawnRadius => Tier switch
        {
            1 => 12f, 2 => 16f, 3 => 25f,
            _ => (Rounds / 8 % 4) switch { 0 => 20f, 1 => 30f, 2 => 35f, _ => 40f }
        };
        public float YawOffset => Tier switch
        {
            1 => 0f,
            2 => (Rounds / 8 % 3) switch { 0 => 0f, 1 => -45f, _ => 45f },
            3 => Rounds / 8 % 4 * 90f,
            _ => Rounds / 32 % 4 * 90f
        };

        public FlatCaptureProgress(int tier)
        {
            if (tier < 1 || tier > 4) throw new ArgumentOutOfRangeException(nameof(tier));
            Tier = tier;
        }

        public bool Record(bool reached)
        {
            int slot = Rounds++ % WindowSize;
            if (window[slot]) Successes--;
            window[slot] = reached;
            if (reached) Successes++;
            if (Tier == 4 || Rounds < WindowSize || Successes < RequiredSuccesses) return false;
            Tier++;
            Rounds = Successes = 0;
            Array.Clear(window, 0, window.Length);
            return true;
        }
    }
}
