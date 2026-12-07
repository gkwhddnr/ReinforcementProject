using System;
using Reinforce.Decision;
using Reinforce.Integration;
using Reinforce.Training;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using ReinProject.Landscape;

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
        private bool rallyPlanned;
        private Vector3? rallyWaypoint;
        private Vector3 waypointProgress;
        private double waypointProgressAt;
        private double combatCoverUntil, nextCombatCoverSearch;
        private Vector3? lastCombatCover;
        private double lastCombatCoverAt;
        private Vector3[] corners = Array.Empty<Vector3>();
        private int cornerIndex;
        public bool PathFailed { get; private set; }
        public bool Arrived { get; private set; }
        public int FailedPlans { get; private set; }
        public int SuccessfulPlans { get; private set; }
        public int RallyDetours { get; private set; }
        public Vector3? CombatCoverGoal { get; private set; }
        public int CombatCoverMoves { get; private set; }
        public int CombatCoverArrivals { get; private set; }
        public int CombatCoverReselections { get; private set; }

        public TeamCommandExecutor(PlayerCombatIntegration source, int agentType, Bounds bounds)
        {
            body = source;
            filter = new NavMeshQueryFilter { agentTypeID = agentType, areaMask = NavMesh.AllAreas };
            minimum = bounds.min; maximum = bounds.max;
        }

        public void Reset()
        {
            planned = PathFailed = Arrived = rallyPlanned = false;
            rallyWaypoint = null;
            CombatCoverGoal = lastCombatCover = null;
            nextCombatCoverSearch = 0;
            CombatCoverMoves = CombatCoverArrivals = CombatCoverReselections = 0;
            nextPlan = 0;
            FailedPlans = SuccessfulPlans = RallyDetours = 0;
        }

        public DecisionAction Execute(TeamCommand command, DecisionAction worker, Vector3 goal, float arrival, double time,
            bool useRallyCover = false)
        {
            bool coverRally = useRallyCover && command == TeamCommand.Rally;
            if (!coverRally && rallyPlanned)
            {
                rallyPlanned = planned = false;
                rallyWaypoint = null;
            }
            if (command == TeamCommand.Autonomous) { planned = false; PathFailed = Arrived = false; return worker; }

            if (coverRally && !rallyPlanned)
            {
                rallyPlanned = true;
                Plan(goal, time);
                if (!PathFailed && FlatDistanceSquared(body.Position, goal) > arrival * arrival)
                {
                    rallyWaypoint = TeamRallyRoute.Find(corners, goal, arrival, filter, minimum, maximum, body.gameObject.scene);
                    if (rallyWaypoint.HasValue)
                    {
                        RallyDetours++;
                        waypointProgress = body.Position;
                        waypointProgressAt = time;
                        planned = false;
                    }
                }
            }

            if (rallyWaypoint.HasValue)
            {
                if (FlatDistanceSquared(body.Position, waypointProgress) >= 0.75f * 0.75f)
                {
                    waypointProgress = body.Position;
                    waypointProgressAt = time;
                }
                if (FlatDistanceSquared(body.Position, rallyWaypoint.Value) <= 1f ||
                    FlatDistanceSquared(body.Position, goal) <= arrival * arrival || time - waypointProgressAt > 3d)
                {
                    rallyWaypoint = null;
                    planned = false;
                }
            }
            Vector3 navigationGoal = rallyWaypoint ?? goal;
            if (!planned || time >= nextPlan || Vector3.SqrMagnitude(destination - navigationGoal) > 4f)
                Plan(navigationGoal, time);
            if (PathFailed && rallyWaypoint.HasValue)
            {
                rallyWaypoint = null;
                Plan(goal, time);
            }

            if (PathFailed) { Arrived = false; return default; }
            Vector3 delta = Vector3.ProjectOnPlane((coverRally ? goal : destination) - body.Position, Vector3.up);
            Arrived = delta.magnitude <= arrival;
            if (Arrived) return worker;
            return FollowPath();
        }

        public bool TryCombatCover(TeamCommand command, DecisionAction worker, Vector3? observedTarget, ArenaMagneticZone zone,
            double time, out DecisionAction action)
        {
            action = worker;
            if (command == TeamCommand.Retreat || zone.IsOutside(body.Position))
            {
                if (CombatCoverGoal.HasValue) StopCombatCover();
                return false;
            }

            if (!CombatCoverGoal.HasValue)
            {
                if (command != TeamCommand.Autonomous || time < nextCombatCoverSearch || !observedTarget.HasValue)
                    return false;
                nextCombatCoverSearch = time + 1d;
                double sinceLastCover = time - lastCombatCoverAt;
                CombatCoverGoal = TeamCombatCover.Find(body.Position, observedTarget.Value, zone, filter, minimum, maximum,
                    body.gameObject.scene, lastCombatCover, sinceLastCover);
                if (!CombatCoverGoal.HasValue) return false;

                if (TeamCombatCover.RevisitCost(CombatCoverGoal.Value, lastCombatCover, sinceLastCover) > 0f)
                    CombatCoverReselections++;
                lastCombatCover = CombatCoverGoal;
                lastCombatCoverAt = time;

                // Keep the selected position while moving out of sight of the acquired target.
                CombatCoverMoves++;
                combatCoverUntil = time + 3d;
                nextCombatCoverSearch = time + 6d;
                rallyPlanned = planned = Arrived = false;
                rallyWaypoint = null;
            }

            Vector3 goal = CombatCoverGoal.Value;
            bool reached = FlatDistanceSquared(body.Position, goal) <= 0.75f * 0.75f;
            if (reached || time >= combatCoverUntil || zone.IsOutside(goal))
            {
                if (reached) CombatCoverArrivals++;
                StopCombatCover();
                return true;
            }

            if (!planned || time >= nextPlan)
            {
                Plan(goal, time);
                if (PathFailed || Array.Exists(corners, zone.IsOutside))
                {
                    StopCombatCover();
                    return true;
                }
            }
            action = FollowPath();
            return true;
        }

        private void StopCombatCover()
        {
            CombatCoverGoal = null;
            planned = Arrived = false;
        }

        private DecisionAction FollowPath()
        {
            while (cornerIndex < corners.Length && Vector3.ProjectOnPlane(corners[cornerIndex] - body.Position, Vector3.up).magnitude <= 0.3f)
                cornerIndex++;
            Vector3 target = cornerIndex < corners.Length ? corners[cornerIndex] : destination;
            Vector3 direction = Vector3.ProjectOnPlane(target - body.Position, Vector3.up);
            float angle = Vector3.SignedAngle(body.transform.forward, direction, Vector3.up);
            int turn = angle < -3f ? 1 : angle > 3f ? 2 : 0;
            return new DecisionAction(Mathf.Abs(angle) < 10f ? 1 : 0, turn, 0, 0);
        }

        private void Plan(Vector3 goal, double time)
        {
            destination = goal; nextPlan = time + 0.5; planned = true;
            PathFailed = !TeamRallyRoute.Inside(goal, minimum, maximum) ||
                !NavMesh.SamplePosition(body.Position, out var start, 3f, filter) ||
                !NavMesh.SamplePosition(goal, out var end, 3f, filter) || !TeamRallyRoute.Inside(end.position, minimum, maximum) ||
                !TeamRallyRoute.TryPath(start.position, end.position, filter, minimum, maximum, path, out corners);
            if (PathFailed) { corners = Array.Empty<Vector3>(); FailedPlans++; }
            else SuccessfulPlans++;
            cornerIndex = 1;
        }

        private static float FlatDistanceSquared(Vector3 first, Vector3 second) =>
            Vector3.ProjectOnPlane(first - second, Vector3.up).sqrMagnitude;
    }

    internal static class TeamCombatCover
    {
        internal const int Version = 2;
        private const float RevisitRadius = 1.25f, RevisitSeconds = 12f, MaximumRevisitCost = 2f;

        internal static Vector3? Find(Vector3 position, Vector3 observer, ArenaMagneticZone zone,
            NavMeshQueryFilter filter, Vector3 minimum, Vector3 maximum, Scene scene,
            Vector3? lastCover = null, double sinceLastCover = 0d)
        {
            if (ArenaCoverQuery.IsHidden(scene, observer, position) ||
                !NavMesh.SamplePosition(position, out var start, 2f, filter))
                return null;

            const float searchDistance = 4f, maximumPath = 6f;
            float bestScore = float.PositiveInfinity;
            Vector3? best = null;
            var path = new NavMeshPath();
            for (int i = 0; i < 8; i++)
            {
                float angle = i * Mathf.PI / 4f;
                Vector3 sample = position + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * searchDistance;
                if (!NavMesh.SamplePosition(sample, out var hit, 1.5f, filter) ||
                    !TeamRallyRoute.Inside(hit.position, minimum, maximum) || zone.IsOutside(hit.position) ||
                    !ArenaCoverQuery.IsHidden(scene, observer, hit.position) ||
                    !TeamRallyRoute.TryPath(start.position, hit.position, filter, minimum, maximum, path, out var corners))
                    continue;

                float length = 0f;
                for (int j = 1; j < corners.Length; j++)
                {
                    if (zone.IsOutside(corners[j])) { length = float.PositiveInfinity; break; }
                    length += Vector3.Distance(corners[j - 1], corners[j]);
                }
                if (length >= maximumPath) continue;
                // Compare valid paths independently of the revisit cost so a recent safe spot stays available.
                float score = length + RevisitCost(hit.position, lastCover, sinceLastCover);
                if (score >= bestScore) continue;
                bestScore = score;
                best = hit.position;
            }
            return best;
        }

        internal static float RevisitCost(Vector3 position, Vector3? lastCover, double sinceLastCover)
        {
            if (!lastCover.HasValue || (position - lastCover.Value).sqrMagnitude > RevisitRadius * RevisitRadius)
                return 0f;
            return MaximumRevisitCost * Mathf.Clamp01(1f - (float)(sinceLastCover / RevisitSeconds));
        }
    }

    internal static class TeamRallyRoute
    {
        private const float MaximumDetour = 1.2f;
        private const float SampleSpacing = 4f;
        private const float MinimumExposureGain = 2f;

        internal static Vector3? Find(Vector3[] direct, Vector3 flag, float arrival, NavMeshQueryFilter filter,
            Vector3 minimum, Vector3 maximum, Scene scene)
        {
            if (direct.Length < 2) return null;
            (float length, float exposure) = Measure(direct, flag, scene, arrival);
            if (length <= arrival || exposure < MinimumExposureGain) return null;

            Vector3 start = direct[0], end = direct[^1];
            Vector3? best = null;
            float bestExposure = exposure - MinimumExposureGain;
            var path = new NavMeshPath();
            for (int quarter = 1; quarter <= 3; quarter++)
            {
                Vector3 point = Along(direct, length * quarter * 0.25f, out Vector3 tangent);
                Vector3 lateral = Vector3.Cross(Vector3.up, tangent).normalized * 4f;
                for (int side = -1; side <= 1; side += 2)
                {
                    if (!NavMesh.SamplePosition(point + lateral * side, out var waypoint, 3f, filter) ||
                        !Inside(waypoint.position, minimum, maximum) ||
                        Vector3.ProjectOnPlane(waypoint.position - flag, Vector3.up).sqrMagnitude <= arrival * arrival ||
                        !TryPath(start, waypoint.position, filter, minimum, maximum, path, out var first) ||
                        !TryPath(waypoint.position, end, filter, minimum, maximum, path, out var second))
                        continue;
                    var a = Measure(first, flag, scene, arrival);
                    var b = Measure(second, flag, scene, arrival);
                    if (a.length + b.length > length * MaximumDetour || a.exposure + b.exposure > bestExposure) continue;
                    bestExposure = a.exposure + b.exposure;
                    best = waypoint.position;
                }
            }
            return best;
        }

        private static Vector3 Along(Vector3[] corners, float remaining, out Vector3 tangent)
        {
            for (int i = 1; i < corners.Length; i++)
            {
                tangent = corners[i] - corners[i - 1];
                float segment = tangent.magnitude;
                if (segment > 0f && remaining <= segment) return corners[i - 1] + tangent * (remaining / segment);
                remaining -= segment;
            }
            tangent = corners[^1] - corners[^2];
            return corners[^1];
        }

        private static (float length, float exposure) Measure(Vector3[] corners, Vector3 flag, Scene scene, float arrival)
        {
            float length = 0f, exposure = 0f;
            Vector3 observer = flag + Vector3.up * 1.55f;
            for (int i = 1; i < corners.Length; i++)
            {
                float segment = Vector3.Distance(corners[i - 1], corners[i]);
                length += segment;
                int samples = Mathf.CeilToInt(segment / SampleSpacing);
                for (int j = 0; j < samples; j++)
                {
                    Vector3 point = Vector3.Lerp(corners[i - 1], corners[i], (j + 0.5f) / samples);
                    if (Vector3.ProjectOnPlane(point - flag, Vector3.up).sqrMagnitude > arrival * arrival &&
                        !ArenaCoverQuery.IsHidden(scene, observer, point))
                        exposure += segment / samples;
                }
            }
            return (length, exposure);
        }

        internal static bool TryPath(Vector3 start, Vector3 end, NavMeshQueryFilter filter,
            Vector3 minimum, Vector3 maximum, NavMeshPath path, out Vector3[] corners)
        {
            corners = Array.Empty<Vector3>();
            if (!NavMesh.CalculatePath(start, end, filter, path) || path.status != NavMeshPathStatus.PathComplete)
                return false;
            corners = path.corners;
            foreach (Vector3 corner in corners)
                if (!Inside(corner, minimum, maximum)) return false;
            return true;
        }

        internal static bool Inside(Vector3 point, Vector3 minimum, Vector3 maximum) =>
            point.x >= minimum.x && point.x <= maximum.x && point.z >= minimum.z && point.z <= maximum.z;
    }
}
