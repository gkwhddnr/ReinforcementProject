using System;
using Reinforcement.Shooting;
using UnityEngine;

namespace ReinProject.Landscape
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ArenaManualMovement), typeof(ArenaManualActor))]
    internal sealed class ArenaManualWeapon : MonoBehaviour
    {
        private static readonly float[] HeadSampleHeights = { .429f, .465f, .486f, .38f };
        [SerializeField] private Transform _eye;
        [SerializeField] private Transform _mount;
        [SerializeField] private Transform _muzzle;
        [SerializeField, Range(5f, 360f)] private float _horizontalFov = 90f;
        [Serializable]
        private sealed class ManualSettings
        {
            public float range = 80f;
            public float accuracy = .75f;
            public float damage = 20f;
            public float headDamage = 30f;
            public float headAimChance = 1f / 7f;
            public float interval = .2f;
            public LayerMask mask = Physics.DefaultRaycastLayers;
            public float tracerSeconds = .05f;
        }

        [SerializeField] private ManualSettings _settings = new ManualSettings();

        private ArenaManualMovement _movement;
        private ArenaManualBallistics _ballistics;
        private ArenaCharacterLadder _ladder;
        private ShotActor[] _opponents = Array.Empty<ShotActor>();
        private System.Random _random;
        private LineRenderer _tracer;
        private Material _tracerMaterial;
        private Pose _spawn;
        private Quaternion _restMuzzleRotation;
        private float _time;
        private float _nextShot;
        private int _episode;
        private int _seed;
        private int _sequence;
        private float _tracerUntil;
        private ShotActor _target;

        public ArenaManualActor Actor { get; private set; }
        public ShotResult LastShot { get; private set; }
        internal bool FireBlockedByTuning { get; set; }

        internal struct Tuning
        {
            internal float Range, Accuracy, BodyDamage, HeadDamage, HorizontalFov;
        }

        internal Tuning ReadTuning() => new Tuning
        {
            Range = _settings.range,
            Accuracy = _settings.accuracy,
            BodyDamage = _settings.damage,
            HeadDamage = _settings.headDamage,
            HorizontalFov = _horizontalFov
        };

        internal void ApplyTuning(Tuning values)
        {
            _settings.range = values.Range;
            _settings.accuracy = values.Accuracy;
            _settings.damage = values.BodyDamage;
            _settings.headDamage = values.HeadDamage;
            _horizontalFov = values.HorizontalFov;
        }

        private void Awake()
        {
            Actor = GetComponent<ArenaManualActor>();
            _movement = GetComponent<ArenaManualMovement>();
            _ballistics = new ArenaManualBallistics(Actor);
            _ladder = GetComponent<ArenaCharacterLadder>();
            _spawn = new Pose(transform.position, transform.rotation);
            _restMuzzleRotation = _muzzle.localRotation;
            _tracer = gameObject.AddComponent<LineRenderer>();
            _tracer.useWorldSpace = true;
            _tracer.positionCount = 2;
            _tracer.widthMultiplier = .045f;
            var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            if (shader)
            {
                _tracerMaterial = new Material(shader) { color = new Color(.1f, .8f, 1f) };
                _tracer.sharedMaterial = _tracerMaterial;
            }
            _tracer.enabled = false;
        }

        internal void Configure(ShotActor[] opponents)
        {
            _opponents = opponents ?? Array.Empty<ShotActor>();
            ResetTest(1, 731);
        }

        internal void ResetTest(int episode, int seed)
        {
            if (_ladder)
                _ladder.CancelClimb();
            Actor.ResetHealth();
            _movement.ResetTo(_spawn);
            _episode = episode;
            _seed = seed;
            _random = new System.Random(seed);
            _time = 0f;
            _nextShot = 0f;
            _sequence = 0;
            _target = null;
            LastShot = default;
            _tracer.enabled = false;
        }

        private void FixedUpdate()
        {
            if (_random == null || !Actor.Alive || (_ladder && _ladder.IsClimbing))
            {
                _target = null;
                return;
            }

            _time += Time.fixedDeltaTime;
            Physics.SyncTransforms();
            var exposed = FindTarget();
            _target = exposed.Actor;

            if (!_target)
            {
                _muzzle.localRotation = _restMuzzleRotation;
                return;
            }

            Vector3 origin = _muzzle.position;
            PointAt((exposed.Body ?? exposed.Head.Value) - origin);
            if (!FireBlockedByTuning && _movement.FireHeld && _time + .000001f >= _nextShot)
                Fire(exposed, origin);
        }

        private Exposure FindTarget()
        {
            var nearest = default(Exposure);
            float nearestDistance = float.PositiveInfinity;
            Vector3 forward = Vector3.ProjectOnPlane(_eye.forward, Vector3.up);
            foreach (var actor in _opponents)
            {
                if (!actor || !actor.isActiveAndEnabled || !actor.Alive || actor.TeamId == Actor.TeamId ||
                    !actor.Capsule || !actor.Capsule.enabled)
                    continue;

                Vector3 center = actor.AimPoint;
                Vector3 offset = center - _eye.position;
                float distance = offset.sqrMagnitude;
                Vector3 horizontal = Vector3.ProjectOnPlane(offset, Vector3.up);
                if (distance > nearestDistance ||
                    (distance == nearestDistance && nearest.Actor && actor.ActorId >= nearest.Actor.ActorId) ||
                    (horizontal.sqrMagnitude > .001f && Vector3.Angle(forward, horizontal) > _horizontalFov * .5f))
                    continue;

                Vector3? body = IsExposed(actor, center, HitRegion.Body) ? center : (Vector3?)null;
                Vector3? head = FindExposedHead(actor, center);
                if (!body.HasValue && !head.HasValue)
                    continue;

                nearest = new Exposure(actor, body, head);
                nearestDistance = distance;
            }

            return nearest;
        }

        private Vector3? FindExposedHead(ShotActor actor, Vector3 center)
        {
            float height = ArenaManualBallistics.MeasureCapsule(actor.Capsule, out Vector3 up, out float radius);
            Vector3 side = Vector3.Cross(up, _eye.position - center).normalized * (radius * .2f);

            foreach (float fraction in HeadSampleHeights)
            {
                Vector3 point = center + up * (height * fraction);
                if (IsExposed(actor, point, HitRegion.Head))
                    return point;
                if (IsExposed(actor, point + side, HitRegion.Head))
                    return point + side;
                if (IsExposed(actor, point - side, HitRegion.Head))
                    return point - side;
            }

            return null;
        }

        private bool IsExposed(ShotActor actor, Vector3 point, HitRegion region)
        {
            Vector3 muzzleOffset = point - _muzzle.position;
            if (muzzleOffset.sqrMagnitude > _settings.range * _settings.range)
                return false;

            Vector3 eyeOffset = point - _eye.position;
            ShotContact sight = _ballistics.Trace(_eye.position, eyeOffset, eyeOffset.magnitude, _settings.mask);
            if (sight.Actor != actor)
                return false;

            ShotContact shot = _ballistics.Trace(_muzzle.position, muzzleOffset, muzzleOffset.magnitude, _settings.mask);
            return shot.Actor == actor && ArenaManualBallistics.RegionAt(actor, shot.Point) == region;
        }

        private void Fire(Exposure exposed, Vector3 origin)
        {
            bool blocked = _ballistics.CheckMount(_mount.position, origin, _settings.mask, out var contact);
            if (blocked && contact.Kind == ContactKind.Actor)
                return;

            double roll = _random.NextDouble();
            bool aimed = roll < _settings.accuracy;
            bool preferHead = aimed && exposed.Head.HasValue &&
                (!exposed.Body.HasValue || roll < _settings.accuracy * _settings.headAimChance);
            Vector3 point = preferHead ? exposed.Head.Value : (exposed.Body ?? exposed.Head.Value);
            Vector3 direction = (point - origin).normalized;
            if (!aimed && !ArenaManualBallistics.TryMissDirection(exposed.Actor, origin, point,
                    _settings.range, _random, out direction))
                return;

            PointAt(direction);
            if (!blocked)
                contact = _ballistics.Trace(origin, direction, _settings.range, _settings.mask);

            var shot = new ShotResult
            {
                EpisodeId = _episode, Seed = _seed, ShooterId = Actor.ActorId, TeamId = Actor.TeamId,
                Sequence = ++_sequence, TargetId = exposed.Actor.ActorId, Time = _time, Origin = origin,
                Direction = direction, AimedAtTarget = aimed, MountBlocked = blocked, Contact = contact
            };
            if (contact.Actor)
            {
                shot.HitActorId = contact.Actor.ActorId;
                shot.Region = ArenaManualBallistics.RegionAt(contact.Actor, contact.Point);
                if (contact.Actor.TeamId != Actor.TeamId && contact.Actor.isActiveAndEnabled && contact.Actor.Alive &&
                    shot.Region != HitRegion.None)
                {
                    shot.Damage = contact.Actor.ReceiveDamage(new DamageRequest
                    {
                        EpisodeId = _episode, Sequence = _sequence, ShooterId = Actor.ActorId, TeamId = Actor.TeamId,
                        TargetId = contact.Actor.ActorId, Time = _time, Point = contact.Point, Region = shot.Region,
                        Amount = shot.Region == HitRegion.Head ? _settings.headDamage : _settings.damage
                    });
                }
            }

            LastShot = shot;
            _nextShot = _time + _settings.interval;
            _tracer.SetPosition(0, origin);
            _tracer.SetPosition(1, contact.Point);
            _tracer.enabled = true;
            _tracerUntil = Time.time + _settings.tracerSeconds;
        }

        private void PointAt(Vector3 direction)
        {
            if (direction.sqrMagnitude <= .0001f)
                return;

            Vector3 up = Mathf.Abs(Vector3.Dot(direction.normalized, transform.up)) > .999f
                ? transform.right : transform.up;
            _muzzle.rotation = Quaternion.LookRotation(direction, up);
        }

        private void Update()
        {
            if (_tracer.enabled && Time.time >= _tracerUntil)
                _tracer.enabled = false;
        }

        private void OnGUI()
        {
            if (FireBlockedByTuning)
                return;

            var shot = LastShot;
            string target = _target ? _target.name : "없음";
            string result = shot.Sequence == 0 ? "대기 중" :
                shot.HitActorId.HasValue ? $"{shot.Region} · 피해 {shot.Damage.Applied:0}" :
                shot.Contact.Kind == ContactKind.Obstacle ? $"엄폐 · {shot.Contact.ObstacleId}" : "빗나감";
            ArenaManualOverlay.Draw(
                $"F8 수동 테스트\n체력 {Actor.Health:0}/{Actor.MaxHealth:0} · 표적 {target}\n최근 사격 {result}\nE 사다리 · R 초기화 · F9 설정", 300f, alignRight: true);
        }

        private void OnDestroy()
        {
            if (_tracerMaterial)
                Destroy(_tracerMaterial);
        }

        private readonly struct Exposure
        {
            internal readonly ShotActor Actor;
            internal readonly Vector3? Body;
            internal readonly Vector3? Head;

            internal Exposure(ShotActor actor, Vector3? body, Vector3? head)
            {
                Actor = actor;
                Body = body;
                Head = head;
            }
        }
    }
}
