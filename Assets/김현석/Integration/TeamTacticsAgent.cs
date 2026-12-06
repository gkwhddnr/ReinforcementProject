using System;
using Reinforce.Training;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;

namespace Reinforce.LearningIntegration
{
    public sealed class TeamTacticsAgent : Agent
    {
        public TeamArenaSession Arena { get; set; }
        public int Slot { get; set; }
        public bool Running { get; set; }
        public TeamCommand Command { get; private set; }
        public double CommandSince { get; private set; }
        private readonly float[] observations = new float[TeamTactics.Observations];

        public override void Initialize() => MaxStep = 0;
        public override void OnEpisodeBegin() => ResetForRound();
        public void ResetForRound() { Command = TeamCommand.Autonomous; CommandSince = 0; }

        public override void CollectObservations(VectorSensor sensor)
        {
            Array.Clear(observations, 0, observations.Length);
            if (Running) Arena.WriteObservations(Slot, observations);
            foreach (float value in observations)
            {
                if (!float.IsFinite(value)) throw new InvalidOperationException("Non-finite team observation.");
                sensor.AddObservation(value);
            }
        }

        public override void OnActionReceived(ActionBuffers actions)
        {
            if (!Running) return;
            var command = (TeamCommand)actions.DiscreteActions[0];
            if (!Arena.CommandAllowed(Slot, command)) command = TeamCommand.Autonomous;
            SetCommand(command);
        }

        internal void SetCommand(TeamCommand command)
        {
            if (command != Command) { Command = command; CommandSince = Arena.Elapsed; }
        }

        public override void WriteDiscreteActionMask(IDiscreteActionMask mask)
        {
            if (!Running) return;
            for (int i = 1; i < TeamTactics.Commands; i++)
                if (!Arena.CommandAllowed(Slot, (TeamCommand)i)) mask.SetActionEnabled(0, i, false);
        }

        public override void Heuristic(in ActionBuffers actionsOut)
            => actionsOut.DiscreteActions.Array[actionsOut.DiscreteActions.Offset] = Running ? (int)Arena.RuleCommand(Slot) : 0;
    }
}
