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
        private const double DemoTurnReversalDelay = 0.30d;
        private readonly PlayerCombatIntegration body;
        private readonly bool demo;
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
        private Vector3? lastObservedTarget;
        private double lastObservedAt, nextFlankSearch;
        private double? blockedSince;
        private int previousDemoTurn;
        private double lastDemoTurnRequestAt;
        private double? reverseRequestedAt;
        private Vector3[] corners = Array.Empty<Vector3>();
        private int cornerIndex;
        public bool PathFailed { get; private set; }
        public bool Arrived { get; private set; }
        public int FailedPlans { get; private set; }
        public int SuccessfulPlans { get; private set; }
        public int RallyDetours { get; private set; }
        public Vector3? CombatCoverGoal { get; private set; }
        public bool IsFlanking { get; private set; }
        public int? CombatTurn { get; private set; }
        public int CombatCoverMoves { get; private set; }
        public int CombatCoverArrivals { get; private set; }
        public int CombatCoverReselections { get; private set; }

        public TeamCommandExecutor(PlayerCombatIntegration source, int agentType, Bounds bounds, bool demo)
        {
            body = source;
            this.demo = demo;
            filter = new NavMeshQueryFilter { agentTypeID = agentType, areaMask = NavMesh.AllAreas };
            minimum = bounds.min; maximum = bounds.max;
        }

        public void Reset()
        {
            planned = PathFailed = Arrived = rallyPlanned = false;
            rallyWaypoint = null;
            CombatCoverGoal = lastCombatCover = null;
            lastObservedTarget = null;
            blockedSince = null;
            nextFlankSearch = 0;
            IsFlanking = false;
            CombatTurn = null;
            previousDemoTurn = 0;
            lastDemoTurnRequestAt = 0d;
            reverseRequestedAt = null;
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

        public bool TryCombatManeuver(TeamCommand command, DecisionAction worker, Vector3? observedTarget, ArenaMagneticZone zone,
            double time, bool allowCoverMoves, bool allowFlank, out DecisionAction action)
        {
            action = worker;
            CombatTurn = null;
            bool retreating = command == TeamCommand.Retreat || zone.IsOutside(body.Position);
            bool clearContact = demo && !retreating && observedTarget.HasValue && HasClearContact(observedTarget.Value, time);
            bool closeContact = clearContact && (observedTarget.Value - body.MuzzlePosition).sqrMagnitude <= 15f * 15f;
            if (demo)
            {
                if (observedTarget.HasValue) { lastObservedTarget = observedTarget; lastObservedAt = time; }
                if (retreating || clearContact || time - lastObservedAt > 8d) blockedSince = null;
                else if (lastObservedTarget.HasValue) blockedSince ??= time;
                if (clearContact) CombatTurn = TurnToward(observedTarget.Value);
            }

            if (retreating || closeContact || (IsFlanking && clearContact) ||
                (CombatCoverGoal.HasValue && !IsFlanking && !allowCoverMoves))
            {
                if (CombatCoverGoal.HasValue) StopCombatCover();
                return false;
            }

            if (!CombatCoverGoal.HasValue)
            {
                if (demo && allowFlank && blockedSince.HasValue && time - blockedSince.Value >= 2.5d && time >= nextFlankSearch)
                {
                    CombatCoverGoal = FindFlankGoal(lastObservedTarget.Value, zone);
                    IsFlanking = CombatCoverGoal.HasValue;
                    nextFlankSearch = time + (IsFlanking ? 10d : 1d);
                }
                if (!IsFlanking)
                {
                    if (!allowCoverMoves || command != TeamCommand.Autonomous || time < nextCombatCoverSearch || !observedTarget.HasValue)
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
                    CombatCoverMoves++;
                }
                // Keep the selected position while moving out of sight of the acquired target.
                combatCoverUntil = time + (IsFlanking ? 6d : 3d);
                nextCombatCoverSearch = time + 6d;
                rallyPlanned = planned = Arrived = false;
                rallyWaypoint = null;
            }

            Vector3 goal = CombatCoverGoal.Value;
            bool reached = FlatDistanceSquared(body.Position, goal) <= 0.75f * 0.75f;
            if (reached || time >= combatCoverUntil || zone.IsOutside(goal))
            {
                if (reached && !IsFlanking) CombatCoverArrivals++;
                StopCombatCover();
                return true;
            }

            // Replanning a fixed route can send a demo actor back to a corner it already passed.
            if (!planned || (!demo && time >= nextPlan))
            {
                Plan(goal, time);
                if (PathFailed || Array.Exists(corners, zone.IsOutside))
                {
                    StopCombatCover();
                    return true;
                }
            }
            if (demo && RemainingPathLeavesZone(zone))
            {
                StopCombatCover();
                return true;
            }
            CombatTurn = null;
            action = FollowPath();
            return true;
        }

        internal int ResolveDemoTurn(int requestedTurn, double time)
        {
            if (CombatTurn.HasValue)
            {
                previousDemoTurn = CombatTurn.Value;
                CombatTurn = null;
                lastDemoTurnRequestAt = time;
                reverseRequestedAt = null;
                return previousDemoTurn;
            }

            if (time - lastDemoTurnRequestAt >= DemoTurnReversalDelay) previousDemoTurn = 0;
            if (requestedTurn != 0)
            {
                lastDemoTurnRequestAt = time;
                if (previousDemoTurn != 0 && requestedTurn != previousDemoTurn)
                {
                    reverseRequestedAt ??= time;
                    if (time - reverseRequestedAt.Value + 0.00001d < DemoTurnReversalDelay) return 0;
                }
                previousDemoTurn = requestedTurn;
            }
            reverseRequestedAt = null;
            return requestedTurn;
        }

        private bool RemainingPathLeavesZone(ArenaMagneticZone zone)
        {
            for (int i = cornerIndex; i < corners.Length; i++)
                if (zone.IsOutside(corners[i])) return true;
            return false;
        }

        private bool HasClearContact(Vector3 observedTarget, double time)
        {
            var shot = body.Weapon.QueryShotLine(observedTarget, time);
            return shot.Valid && !shot.OutOfRange && !shot.MountBlocked && body.Weapon.Target && shot.Contact.Actor == body.Weapon.Target;
        }

        private int TurnToward(Vector3 target)
        {
            Vector3 direction = Vector3.ProjectOnPlane(target - body.Position, Vector3.up);
            float angle = Vector3.SignedAngle(body.transform.forward, direction, Vector3.up);
            return TurnSign(angle);
        }

        private Vector3? FindFlankGoal(Vector3 lastSeen, ArenaMagneticZone zone)
        {
            var scene = body.gameObject.scene;
            Vector3 toward = Vector3.ProjectOnPlane(lastSeen - body.Position, Vector3.up);
            if (toward.sqrMagnitude < 5f * 5f || toward.sqrMagnitude > 40f * 40f ||
                !ArenaCoverQuery.TryGetOccluder(scene, body.MuzzlePosition, lastSeen, out _, out _) ||
                !NavMesh.SamplePosition(body.Position, out var start, 2f, filter)) return null;

            Vector3 forward = toward.normalized;
            Vector3 lateral = Vector3.Cross(Vector3.up, forward);
            Vector3? best = null;
            float bestLength = 16f;
            var candidatePath = new NavMeshPath();
            for (int distance = 5; distance <= 9; distance += 4)
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 desired = start.position + lateral * (distance * side) + forward * 2f;
                    if (!NavMesh.SamplePosition(desired, out var end, 2.5f, filter) || zone.IsOutside(end.position) ||
                        ArenaCoverQuery.TryGetOccluder(scene, end.position + Vector3.up * 1.24f, lastSeen, out _, out _) ||
                        !TeamRallyRoute.TryPath(start.position, end.position, filter, minimum, maximum, candidatePath, out var route) ||
                        Array.Exists(route, zone.IsOutside)) continue;
                    float length = 0f;
                    for (int i = 1; i < route.Length; i++) length += Vector3.Distance(route[i - 1], route[i]);
                    if (length >= bestLength) continue;
                    bestLength = length;
                    best = end.position;
                }
            return best;
        }

        private void StopCombatCover()
        {
            CombatCoverGoal = null;
            IsFlanking = false;
            planned = Arrived = false;
        }

        private DecisionAction FollowPath()
        {
            while (cornerIndex < corners.Length && Vector3.ProjectOnPlane(corners[cornerIndex] - body.Position, Vector3.up).magnitude <= 0.3f)
                cornerIndex++;
            Vector3 target = cornerIndex < corners.Length ? corners[cornerIndex] : destination;
            Vector3 direction = Vector3.ProjectOnPlane(target - body.Position, Vector3.up);
            float angle = Vector3.SignedAngle(body.transform.forward, direction, Vector3.up);
            int sign = TurnSign(angle);
            int turn = sign < 0 ? 1 : sign > 0 ? 2 : 0;
            return new DecisionAction(Mathf.Abs(angle) < 10f ? 1 : 0, turn, 0, 0);
        }

        private int TurnSign(float angle)
        {
            float deadZone = demo ? 5f : 3f;
            return angle < -deadZone ? -1 : angle > deadZone ? 1 : 0;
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
