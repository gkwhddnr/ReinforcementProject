using System;
using Reinforcement.Shooting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ReinProject.Landscape
{
    // The manual shooter consumes the same hit records as the arena, with its own ray rules.
    internal sealed class ArenaManualBallistics
    {
        private const float OriginRadius = .001f;
        private readonly ShotActor _owner;
        private readonly ArenaEnvironment _arena;
        private RaycastHit[] _hits = new RaycastHit[16];
        private Collider[] _overlaps = new Collider[8];

        internal ArenaManualBallistics(ShotActor owner)
        {
            _owner = owner;
            _arena = owner.GetComponentInParent<ArenaEnvironment>();
        }

        internal ShotContact Trace(Vector3 origin, Vector3 direction, float distance, int mask)
        {
            var best = new ShotContact { Point = origin + direction.normalized * distance, Distance = distance };
            if (distance <= 0f || direction == Vector3.zero)
                return best;
            if (TryContactAtOrigin(origin, mask, out ShotContact inside))
                return inside;

            var physics = _owner.gameObject.scene.GetPhysicsScene();
            int count;
            while ((count = physics.Raycast(origin, direction.normalized, _hits, distance, mask,
                        QueryTriggerInteraction.Ignore)) == _hits.Length)
                Array.Resize(ref _hits, _hits.Length * 2);

            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = _hits[i];
                if (hit.distance <= best.Distance && TryContact(hit.collider, hit.point, hit.distance, out var candidate))
                    PickNearest(candidate, ref best);
            }
            return best;
        }

        internal bool CheckMount(Vector3 mount, Vector3 muzzle, int mask, out ShotContact contact)
        {
            if (TryContactAtOrigin(muzzle, mask, out contact))
                return true;
            Vector3 axis = muzzle - mount;
            contact = Trace(mount, axis, axis.magnitude, mask);
            return contact.Kind != ContactKind.None;
        }

        private bool TryContactAtOrigin(Vector3 origin, int mask, out ShotContact contact)
        {
            var physics = _owner.gameObject.scene.GetPhysicsScene();
            int count;
            while ((count = physics.OverlapSphere(origin, OriginRadius, _overlaps, mask,
                        QueryTriggerInteraction.Ignore)) == _overlaps.Length)
                Array.Resize(ref _overlaps, _overlaps.Length * 2);

            contact = default;
            for (int i = 0; i < count; i++)
                if (TryContact(_overlaps[i], origin, 0f, out var candidate))
                    PickNearest(candidate, ref contact);
            return contact.Kind != ContactKind.None;
        }

        private bool TryContact(Collider collider, Vector3 point, float distance, out ShotContact contact)
        {
            contact = default;
            if (!collider || collider.gameObject.scene != _owner.gameObject.scene)
                return false;

            var actor = collider.GetComponentInParent<ShotActor>();
            if (actor == _owner)
                return false;

            string id = null;
            if (!actor && _arena)
            {
                switch (_arena.GetCollisionKind(collider))
                {
                    case ArenaCollisionKind.Decoration: return false;
                    case ArenaCollisionKind.Terrain: id = _arena.MapId + "/terrain"; break;
                    case ArenaCollisionKind.Boundary: id = _arena.MapId + "/boundary"; break;
                    case ArenaCollisionKind.Cover:
                        if (_arena.TryGetCover(collider, out ArenaCoverEntry entry))
                            id = entry.Id;
                        break;
                }
            }

            contact = new ShotContact
            {
                Kind = actor ? ContactKind.Actor : ContactKind.Obstacle,
                Actor = actor, Collider = collider, Point = point, Distance = distance, ObstacleId = id
            };
            return true;
        }

        private static void PickNearest(ShotContact candidate, ref ShotContact best)
        {
            if (best.Kind == ContactKind.None || candidate.Distance < best.Distance ||
                (candidate.Distance == best.Distance && candidate.Kind == ContactKind.Obstacle && best.Actor))
                best = candidate;
        }

        internal static bool TryMissDirection(ShotActor target, Vector3 origin, Vector3 point, float range,
            System.Random random, out Vector3 direction)
        {
            direction = Vector3.zero;
            Vector3 offset = point - origin;
            var shape = target.Capsule;
            if (offset.sqrMagnitude < .000001f || shape.ClosestPoint(origin) == origin)
                return false;

            Vector3 forward = offset.normalized;
            Vector3 right = Vector3.Cross(Mathf.Abs(forward.y) > .9f ? Vector3.right : Vector3.up, forward).normalized;
            Vector3 up = Vector3.Cross(forward, right);
            Bounds bounds = shape.bounds;
            float radius = (bounds.center - point).magnitude + bounds.extents.magnitude;
            float tangent = Mathf.Asin(Mathf.Clamp01(radius / offset.magnitude));
            for (int i = 0; i < 8; i++)
            {
                float rotation = (float)random.NextDouble() * 2f * Mathf.PI;
                Vector3 side = Mathf.Cos(rotation) * right + Mathf.Sin(rotation) * up;
                float angle = Mathf.Min(89f * Mathf.Deg2Rad, tangent * (1.05f + .06f * i));
                direction = (Mathf.Cos(angle) * forward + Mathf.Sin(angle) * side).normalized;
                if (!shape.Raycast(new Ray(origin, direction), out _, range))
                    return true;
            }
            return false;
        }

        internal static float MeasureCapsule(CapsuleCollider shape, out Vector3 axis, out float radius)
        {
            Vector3 localAxis = Vector3.zero;
            localAxis[shape.direction] = 1f;
            Vector3 transformedAxis = shape.transform.TransformVector(localAxis);
            axis = transformedAxis.normalized;
            Vector3 scale = shape.transform.lossyScale;
            radius = shape.radius * Mathf.Max(Mathf.Abs(scale[(shape.direction + 1) % 3]),
                Mathf.Abs(scale[(shape.direction + 2) % 3]));
            return Mathf.Max(shape.height * transformedAxis.magnitude, 2f * radius);
        }

        internal static HitRegion RegionAt(ShotActor target, Vector3 point)
        {
            if (!target.Capsule)
                return HitRegion.None;

            float height = MeasureCapsule(target.Capsule, out Vector3 axis, out _);
            float relative = Vector3.Dot(point - target.AimPoint, axis);
            return relative >= height * (0.5f - 1f / 7f) ? HitRegion.Head : HitRegion.Body;
        }
    }
}
