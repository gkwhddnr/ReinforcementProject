using System;
using Reinforce.Decision;
using Reinforce.Integration;
using Reinforce.Training;
using UnityEngine;
using UnityEngine.AI;

namespace Reinforce.LearningIntegration
{
    public sealed class TeamCommandExecutor
    {
        private readonly PlayerCombatIntegration body;
        private readonly NavMeshQueryFilter filter;
        private readonly NavMeshPath path = new NavMeshPath();
        private readonly Vector3 minimum, maximum;
        private Vector3 destination;
        private double nextPlan;
        private bool planned;
        private Vector3[] corners = Array.Empty<Vector3>();
        private int cornerIndex;
        public bool PathFailed { get; private set; }
        public bool Arrived { get; private set; }
        public int FailedPlans { get; private set; }
        public int SuccessfulPlans { get; private set; }

        public TeamCommandExecutor(PlayerCombatIntegration source, int agentType, Bounds bounds)
        {
            body = source;
            filter = new NavMeshQueryFilter { agentTypeID = agentType, areaMask = NavMesh.AllAreas };
            minimum = bounds.min; maximum = bounds.max;
        }

        public void Reset() { planned = PathFailed = Arrived = false; nextPlan = 0; FailedPlans = SuccessfulPlans = 0; }

        public DecisionAction Execute(TeamCommand command, DecisionAction worker, Vector3 goal, float arrival, double time)
        {
            if (command == TeamCommand.Autonomous) { planned = false; PathFailed = Arrived = false; return worker; }
            if (!planned || time >= nextPlan || Vector3.SqrMagnitude(destination - goal) > 4f)
            {
                destination = goal; nextPlan = time + 0.5; planned = true;
                PathFailed = !Inside(goal) || !NavMesh.SamplePosition(body.Position, out var start, 3f, filter) ||
                    !NavMesh.SamplePosition(goal, out var end, 3f, filter) || !Inside(end.position) ||
                    !NavMesh.CalculatePath(start.position, end.position, filter, path) || path.status != NavMeshPathStatus.PathComplete;
                if (!PathFailed)
                    foreach (Vector3 corner in path.corners) if (!Inside(corner)) { PathFailed = true; break; }
                corners = PathFailed ? Array.Empty<Vector3>() : path.corners;
                cornerIndex = 1;
                if (PathFailed) FailedPlans++; else SuccessfulPlans++;
            }
            if (PathFailed) { Arrived = false; return default; }
            Vector3 delta = Vector3.ProjectOnPlane(destination - body.Position, Vector3.up);
            Arrived = delta.magnitude <= arrival;
            if (Arrived) return worker;
            while (cornerIndex < corners.Length && Vector3.ProjectOnPlane(corners[cornerIndex] - body.Position, Vector3.up).magnitude <= 0.3f)
                cornerIndex++;
            Vector3 target = cornerIndex < corners.Length ? corners[cornerIndex] : destination;
            Vector3 direction = Vector3.ProjectOnPlane(target - body.Position, Vector3.up);
            float angle = Vector3.SignedAngle(body.transform.forward, direction, Vector3.up);
            int turn = angle < -3f ? 1 : angle > 3f ? 2 : 0;
            return new DecisionAction(Mathf.Abs(angle) < 10f ? 1 : 0, turn, 0, 0);
        }

        private bool Inside(Vector3 point) => point.x >= minimum.x && point.x <= maximum.x && point.z >= minimum.z && point.z <= maximum.z;
    }
}
