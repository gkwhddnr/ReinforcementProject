using System;
using UnityEngine;

namespace Reinforce.Training
{
    [CreateAssetMenu(menuName = "Reinforcement/Learning Settings")]
    public sealed class LearningSettings : ScriptableObject
    {
        public const string Schema = "duel-v3-21-5323-zone";
        [Header("Provisional: discuss rotation and decision timing")]
        [Min(1)] public int decisionPeriod = 5;
        [Min(0)] public float turnDegreesPerSecond = 15f;
        public int runSeed = 42;
        [Min(0)] public float reactionDelay = 0.2f;
        [Min(0.01f)] public float coverSensorRange = 10f;
        [Min(0.01f)] public float coverSampleSeconds = 0.1f;
        [Min(0.01f)] public float coverHoldSeconds = 0.5f;
        [Min(0.01f)] public float engagementGapSeconds = 2f;
        [Header("Provisional terminal bonus weights; all can be disabled")]
        public bool enableBonuses = true;
        public float damageDealtWeight = 0.4f;
        public float damageReceivedWeight = -0.4f;
        public float survivalWeight = 0.1f;
        public float noEngagementPenalty = -0.1f;
        public float firstEngagementWeight = 0.2f;

        public void Validate()
        {
            if (decisionPeriod < 1 || decisionPeriod > 20 || !Positive(turnDegreesPerSecond) ||
                !Finite(reactionDelay) || reactionDelay < 0 || !Positive(coverSensorRange) ||
                !Positive(coverSampleSeconds) || !Positive(coverHoldSeconds) ||
                !Positive(engagementGapSeconds) || coverSampleSeconds > coverHoldSeconds ||
                !Finite(damageDealtWeight) || !Finite(damageReceivedWeight) || !Finite(survivalWeight) ||
                !Finite(noEngagementPenalty) || !Finite(firstEngagementWeight))
                throw new ArgumentException("Invalid learning settings; timings/scales must be finite and positive.");
        }

        private static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
        private static bool Positive(float x) => Finite(x) && x > 0f;
    }
}
