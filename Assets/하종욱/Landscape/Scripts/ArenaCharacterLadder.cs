using System.Collections;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

namespace ReinProject.Landscape
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CharacterController))]
    public sealed class ArenaCharacterLadder : MonoBehaviour
    {
        [SerializeField, Min(.1f)] private float _climbSpeed = 2.8f;
        [SerializeField] private bool _climbOnForwardInput;

        private const float CommandReach = 2.25f;
        private const float ApproachReach = 1f;
        private readonly Collider[] _landingHits = new Collider[16];
        private Reinforce.Movement.PlayerMovementController _movement;
        private ArenaManualActor _manualActor;
        private Behaviour _motor;
        private CharacterController _controller;
        private ArenaLadder[] _ladders;
        private Coroutine _climb;
        private Vector3 _safePosition;
        private bool _resumeMovement;
        private bool _resumeCollider;
        private bool _forwardClimbConsumed;

        public bool IsClimbing => _climb != null;
        private bool IsDead => _manualActor ? !_manualActor.Alive : _movement && _movement.IsDead;

        private void Awake()
        {
            _movement = GetComponent<Reinforce.Movement.PlayerMovementController>();
            _manualActor = GetComponent<ArenaManualActor>();
            _motor = _manualActor ? (Behaviour)GetComponent<ArenaManualMovement>() : _movement;
            _controller = GetComponent<CharacterController>();
            var environment = GetComponentInParent<ArenaEnvironment>();
            _ladders = environment ? environment.GetComponentsInChildren<ArenaLadder>() : System.Array.Empty<ArenaLadder>();
        }

        private void Update()
        {
            if (!_climbOnForwardInput || !_movement || !_movement.enabled)
                return;

            if (_movement.CurrentInput.MoveVector.y <= .5f)
                _forwardClimbConsumed = false;
            else if (!_forwardClimbConsumed && TryClimb(ApproachReach, true))
                _forwardClimbConsumed = true;
        }

        public bool TryClimbNearest() => TryClimb(CommandReach, false);

        private bool TryClimb(float reach, bool requireFacing)
        {
            if (!isActiveAndEnabled || !_motor || IsClimbing || IsDead)
                return false;

            Vector3 feet = transform.position;
            var best = default(Route);
            float closest = reach * reach;

            foreach (ArenaLadder ladder in _ladders)
            {
                if (!ladder || !ladder.isActiveAndEnabled || !ladder.TryGetComponent(out NavMeshLink link) ||
                    !link.isActiveAndEnabled || !link.activated)
                    continue;

                Vector3 start = LinkPosition(link.transform, link.startTransform, link.startPoint);
                Vector3 end = LinkPosition(link.transform, link.endTransform, link.endPoint);
                bool reverse = link.bidirectional && (feet - end).sqrMagnitude < (feet - start).sqrMagnitude;
                Vector3 near = reverse ? end : start;
                Vector3 far = reverse ? start : end;
                float distance = (feet - near).sqrMagnitude;
                if (distance > closest || Mathf.Abs(feet.y - near.y) > .6f)
                    continue;

                bool up = near.y <= far.y;
                Vector3 first = up ? ladder.ClimbBottom : ladder.ClimbTop;
                Vector3 second = up ? ladder.ClimbTop : ladder.ClimbBottom;
                Vector3 toward = Vector3.ProjectOnPlane(first - feet, Vector3.up);
                if (requireFacing && toward.sqrMagnitude > .0025f &&
                    Vector3.Dot(transform.forward, toward.normalized) < .4f)
                    continue;

                var filter = new NavMeshQueryFilter { agentTypeID = link.agentTypeID, areaMask = NavMesh.AllAreas };
                if (!TryFindLanding(near, filter, out Vector3 approach) ||
                    !TryFindLanding(far, filter, out Vector3 landing) ||
                    !TryFindLanding(feet, filter, out Vector3 standing) ||
                    NavMesh.Raycast(standing, approach, out _, filter) || !IsClear(landing))
                    continue;

                first.y = approach.y;
                second.y = landing.y;
                best = new Route(ladder, approach, first, second, landing);
                closest = distance;
            }

            if (!best.Ladder)
                return false;

            _safePosition = transform.position;
            _resumeMovement = _motor.enabled;
            _resumeCollider = _controller.enabled;
            _motor.enabled = false;
            _controller.enabled = false;
            _climb = StartCoroutine(Climb(best));
            return true;
        }

        public void CancelClimb()
        {
            if (!IsClimbing)
                return;

            StopCoroutine(_climb);
            FinishClimb(_safePosition);
        }

        private static Vector3 LinkPosition(Transform link, Transform anchor, Vector3 localPoint)
        {
            return anchor != null ? anchor.position : link.position + link.rotation * localPoint;
        }

        private static bool TryFindLanding(Vector3 point, NavMeshQueryFilter filter, out Vector3 destination)
        {
            destination = point;
            if (!NavMesh.SamplePosition(point, out NavMeshHit hit, .6f, filter) ||
                Mathf.Abs(hit.position.y - point.y) > .4f)
                return false;

            destination = hit.position;
            return true;
        }

        private IEnumerator Climb(Route route)
        {
            yield return WalkTo(route.Approach);
            yield return WalkTo(route.Entry);
            yield return WalkTo(route.Exit);
            yield return WalkTo(route.Landing);
            FinishClimb(!IsDead && IsClear(route.Landing) ? route.Landing : _safePosition);
        }

        private IEnumerator WalkTo(Vector3 destination)
        {
            while (!IsDead && (transform.position - destination).sqrMagnitude > .000001f)
            {
                transform.position = Vector3.MoveTowards(transform.position, destination, _climbSpeed * Time.deltaTime);
                yield return null;
            }
        }

        private bool IsClear(Vector3 position)
        {
            float radius = _controller.radius * .95f;
            Vector3 lower = position + Vector3.up * (radius + .05f);
            Vector3 upper = position + Vector3.up * Mathf.Max(radius + .05f, _controller.height - radius);
            int count = gameObject.scene.GetPhysicsScene().OverlapCapsule(lower, upper, radius,
                _landingHits, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count == _landingHits.Length)
                return false;

            for (int i = 0; i < count; i++)
                if (_landingHits[i] && !_landingHits[i].transform.IsChildOf(transform))
                    return false;

            return true;
        }

        private void FinishClimb(Vector3 destination)
        {
            transform.position = destination;
            _controller.enabled = _resumeCollider;
            _motor.enabled = _resumeMovement;
            _climb = null;
        }

        private void OnDisable() => CancelClimb();

        private readonly struct Route
        {
            internal readonly ArenaLadder Ladder;
            internal readonly Vector3 Approach, Entry, Exit, Landing;

            internal Route(ArenaLadder ladder, Vector3 approach, Vector3 entry, Vector3 exit, Vector3 landing)
            {
                Ladder = ladder;
                Approach = approach;
                Entry = entry;
                Exit = exit;
                Landing = landing;
            }
        }
    }
}
