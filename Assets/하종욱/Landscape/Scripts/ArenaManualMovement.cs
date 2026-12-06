using UnityEngine;
using UnityEngine.SceneManagement;

namespace ReinProject.Landscape
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CharacterController))]
    internal sealed class ArenaManualMovement : MonoBehaviour
    {
        [SerializeField, Min(.1f)] private float _walkSpeed = 8f;
        [SerializeField, Min(.1f)] private float _sprintSpeed = 12f;
        [SerializeField, Min(.1f)] private float _crouchSpeed = 4.5f;
        [SerializeField, Min(0f)] private float _rotationSpeed = 360f;
        [SerializeField, Min(0f)] private float _gravity = 19.6f;
        [SerializeField] private float _standingHeight = 2f;
        [SerializeField] private float _crouchingHeight = 1.2f;

        private readonly Collider[] _headroom = new Collider[16];
        private readonly RaycastHit[] _groundHits = new RaycastHit[16];
        private CharacterController _controller;
        private ArenaManualActor _actor;
        private Transform _visual, _visor, _eye, _mount;
        private Vector2 _move;
        private Vector3 _look;
        private bool _sprint, _crouch;
        private float _verticalSpeed;

        internal float WalkSpeed => _walkSpeed;
        internal float SprintSpeed => _sprintSpeed;
        internal float CrouchSpeed => _crouchSpeed;
        internal float SpeedMultiplier { get; set; } = 1f;
        internal bool IsCrouched { get; private set; }
        internal bool FireHeld { get; private set; }

        private void Awake()
        {
            _controller = GetComponent<CharacterController>();
            _actor = GetComponent<ArenaManualActor>();
            _visual = transform.Find("Visual");
            _visor = transform.Find("Visor");
            _eye = transform.Find("Eye");
            _mount = transform.Find("Mount");
            ApplyPosture(false);
        }

        internal void SetInput(Vector2 move, Vector3 look, bool sprint, bool crouch, bool fire)
        {
            _move = Vector2.ClampMagnitude(move, 1f);
            _look = look;
            _sprint = sprint;
            _crouch = crouch;
            FireHeld = fire;
        }

        internal void ResetTo(Pose pose)
        {
            _controller.enabled = false;
            transform.SetPositionAndRotation(pose.position, pose.rotation);
            ApplyPosture(false);
            _controller.enabled = true;
            _verticalSpeed = 0f;
            SetInput(Vector2.zero, pose.rotation * Vector3.forward, false, false, false);
        }

        private void Update()
        {
            if (!_actor.Alive || !_controller.enabled)
                return;

            if (_look.sqrMagnitude > .0001f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(_look),
                    _rotationSpeed * Time.deltaTime);

            if (_crouch != IsCrouched && (_crouch || CanStand()))
                ApplyPosture(_crouch);

            float speed = (IsCrouched ? _crouchSpeed : _sprint ? _sprintSpeed : _walkSpeed) * SpeedMultiplier;
            Vector3 horizontal = (_look.sqrMagnitude > .0001f ? Quaternion.LookRotation(_look) : transform.rotation) *
                new Vector3(_move.x, 0f, _move.y);
            bool grounded = _controller.isGrounded;
            Vector3 supportNormal = Vector3.up;
            Vector3 movement = horizontal * speed;
            if (horizontal.sqrMagnitude > .0001f && TryGetGroundNormal(out Vector3 groundNormal))
            {
                grounded = true;
                movement = FollowSlope(horizontal, speed, groundNormal);
                if (movement.y > 0f)
                    supportNormal = groundNormal;
            }

            _verticalSpeed = grounded && _verticalSpeed < 0f
                ? -2f : _verticalSpeed - _gravity * Time.deltaTime;
            // On climbs, world-down pressure would cancel part of the uphill movement.
            CollisionFlags hit = _controller.Move((movement + supportNormal * _verticalSpeed) * Time.deltaTime);
            if ((hit & CollisionFlags.Above) != 0 && _verticalSpeed > 0f)
                _verticalSpeed = 0f;
        }

        private bool TryGetGroundNormal(out Vector3 normal)
        {
            // On a slope, the capsule can rest higher than the surface directly beneath its center.
            float radius = _controller.radius;
            float shallowestNormalY = Mathf.Cos(_controller.slopeLimit * Mathf.Deg2Rad);
            Vector3 origin = transform.position + Vector3.up * radius;
            float reach = (radius + _controller.skinWidth) / Mathf.Max(.1f, shallowestNormalY);
            int count = gameObject.scene.GetPhysicsScene().Raycast(origin, Vector3.down, _groundHits,
                reach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            normal = Vector3.up;
            float distance = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = _groundHits[i];
                if (hit.distance >= distance || hit.collider.transform.IsChildOf(transform))
                    continue;

                distance = hit.distance;
                normal = hit.normal;
            }

            // The controller can report no contact for a frame while moving tangent to a slope.
            return normal.y >= shallowestNormalY && distance * normal.y <= radius + _controller.skinWidth;
        }

        private Vector3 FollowSlope(Vector3 horizontal, float speed, Vector3 normal)
        {
            float slopeAngle = Vector3.Angle(Vector3.up, normal);
            Vector3 downhill = Vector3.ProjectOnPlane(normal, Vector3.up).normalized;
            float alignment = Vector3.Dot(horizontal.normalized, downhill);
            if (slopeAngle > 15f)
            {
                if (alignment < -.001f)
                {
                    float steepness = slopeAngle / _controller.slopeLimit;
                    speed *= Mathf.Clamp(normal.y * (1f - .6f * steepness * steepness), .15f, 1f);
                }
                else if (alignment > .001f)
                {
                    speed *= 1.05f;
                }
            }

            return Vector3.ProjectOnPlane(horizontal, normal).normalized * (horizontal.magnitude * speed);
        }

        private bool CanStand()
        {
            float radius = _controller.radius * .95f;
            Vector3 lower = transform.position + Vector3.up * Mathf.Max(radius + .04f, _crouchingHeight - radius);
            Vector3 upper = transform.position + Vector3.up * (_standingHeight - radius);
            int count = gameObject.scene.GetPhysicsScene().OverlapCapsule(lower, upper, radius,
                _headroom, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count == _headroom.Length)
                return false;

            for (int i = 0; i < count; i++)
                if (_headroom[i] && !_headroom[i].transform.IsChildOf(transform))
                    return false;
            return true;
        }

        private void ApplyPosture(bool crouch)
        {
            IsCrouched = crouch;
            float height = crouch ? _crouchingHeight : _standingHeight;
            _controller.height = height;
            _controller.center = Vector3.up * (height * .5f);
            _actor.SetHitHeight(height, _controller.radius);
            if (_visual)
            {
                var scale = _visual.localScale;
                scale.y = height / _standingHeight;
                _visual.localScale = scale;
                _visual.localPosition = Vector3.up * (height * .5f);
            }
            if (_visor)
                _visor.localPosition = new Vector3(0f, crouch ? .9f : 1.5f, .4f);
            if (_eye)
                _eye.localPosition = Vector3.up * (height - .18f);
            if (_mount)
                _mount.localPosition = Vector3.up * (height * .62f);
        }
    }
}
