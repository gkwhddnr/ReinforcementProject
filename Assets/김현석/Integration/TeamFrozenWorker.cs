using System;
using Reinforce.Decision;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;

namespace Reinforce.LearningIntegration
{
    // This Agent is always InferenceOnly; only TeamTacticsAgent communicates with the trainer.
    public sealed class TeamFrozenWorker : Agent
    {
        public OutdoorArenaLearningBridge Bridge { get; set; }
        public bool Running { get; set; }
        public DecisionAction Action { get; private set; }
        private readonly float[] observations = new float[ObservationFrame.Size];

        public override void Initialize() => MaxStep = 0;
        public override void OnEpisodeBegin() => ResetForRound();
        public void ResetForRound() => Action = default;

        public void Read(float[] destination)
        {
            if (!Bridge || !Bridge.TryReadObservation(out var frame))
                throw new InvalidOperationException("Frozen worker bridge is not ready.");
            frame.WriteTo(observations);
            Array.Copy(observations, destination, observations.Length);
        }

        public override void CollectObservations(VectorSensor sensor)
        {
            if (Running) Read(observations);
            else Array.Clear(observations, 0, observations.Length);
            foreach (float value in observations) sensor.AddObservation(value);
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            if (!Running) return;
            var a = actions.DiscreteActions;
            Action = new DecisionAction(a[0], a[1], a[2], a[3]);
        }
    }
}
