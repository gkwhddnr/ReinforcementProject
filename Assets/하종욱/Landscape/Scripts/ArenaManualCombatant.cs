using Reinforce.Integration;
using Reinforcement.Shooting;
using Unity.MLAgents;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace ReinProject.Landscape
{
    [DefaultExecutionOrder(-75)]
    [DisallowMultipleComponent]
    internal sealed class ArenaManualCombatant : MonoBehaviour
    {
        private const float CameraDistance = 5.5f;
        private const float LookSensitivity = .2f;

        [SerializeField] private ArenaManualWeapon _combatantTemplate;
        [SerializeField] private Camera _overviewCamera;
        [SerializeField] private Camera _testCamera;

        private ArenaManualWeapon _combat;
        private ArenaCharacterLadder _ladder;
        private ArenaManualMovement _movement;
        private ArenaManualTuning _tuning;
        private bool _tuningOpen;
        private bool _restoreOverview;
        private ManualParticipant _participantA;
        private ManualParticipant _participantB;

        internal bool IsActive => _combat != null;
        private int _episode;
        private float _yaw;
        private float _pitch;

        private void Update()
        {
#if ENABLE_INPUT_SYSTEM
            var keyboard = Keyboard.current;
            bool toggle = keyboard?.f8Key.wasPressedThisFrame == true;
            bool reset = keyboard?.rKey.wasPressedThisFrame == true;
            bool climb = keyboard?.eKey.wasPressedThisFrame == true;
            bool settings = keyboard?.f9Key.wasPressedThisFrame == true;
#else
            bool toggle = Input.GetKeyDown(KeyCode.F8);
            bool reset = Input.GetKeyDown(KeyCode.R);
            bool climb = Input.GetKeyDown(KeyCode.E);
            bool settings = Input.GetKeyDown(KeyCode.F9);
#endif
            if (toggle)
            {
                if (_combat)
                    StopManualTest();
                else
                    StartManualTest();
                return;
            }

            if (!_combat)
                return;

            if (settings)
            {
                _tuningOpen = !_tuningOpen;
                _combat.FireBlockedByTuning = _tuningOpen;
                if (_tuningOpen)
                    _movement.SetInput(Vector2.zero, Facing, false, _movement.IsCrouched, false);
                return;
            }

            if (_tuningOpen)
            {
                UpdateTuning();
                return;
            }

            if (IsOrbiting())
            {
#if ENABLE_INPUT_SYSTEM
                Vector2 delta = Mouse.current.delta.ReadValue();
#else
                var delta = new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y"));
#endif
                _yaw += delta.x * LookSensitivity;
                _pitch = Mathf.Clamp(_pitch - delta.y * LookSensitivity, 8f, 70f);
            }

            if (reset)
            {
                _ladder?.CancelClimb();
                _episode++;
                _combat.ResetTest(_episode, 731 + _episode);
                _tuning.Apply(_movement, _combat);
            }
            else if (climb && _ladder)
            {
                _ladder.TryClimbNearest();
            }

            ReadMovementInput();
        }

        private Vector3 Facing => Quaternion.Euler(0f, _yaw, 0f) * Vector3.forward;

        private void ReadMovementInput()
        {
#if ENABLE_INPUT_SYSTEM
            var key = Keyboard.current;
            var mouse = Mouse.current;
            if (key == null)
            {
                _movement.SetInput(Vector2.zero, Facing, false, false, false);
                return;
            }

            float x = ((key.dKey.isPressed || key.rightArrowKey.isPressed) ? 1f : 0f) -
                ((key.aKey.isPressed || key.leftArrowKey.isPressed) ? 1f : 0f);
            float z = ((key.wKey.isPressed || key.upArrowKey.isPressed) ? 1f : 0f) -
                ((key.sKey.isPressed || key.downArrowKey.isPressed) ? 1f : 0f);
            _movement.SetInput(new Vector2(x, z), Facing, key.shiftKey.isPressed,
                key.ctrlKey.isPressed || key.cKey.isPressed, key.spaceKey.isPressed || mouse?.leftButton.isPressed == true);
#else
            _movement.SetInput(new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical")), Facing,
                Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift),
                Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) || Input.GetKey(KeyCode.C),
                Input.GetKey(KeyCode.Space) || Input.GetMouseButton(0));
#endif
        }

        private bool ValidateTemplate()
        {
            var template = _combatantTemplate.gameObject;
            if (template.activeSelf || !template.GetComponent<ArenaManualMovement>() ||
                !template.GetComponent<ArenaManualActor>() ||
                template.GetComponentInChildren<Reinforce.Movement.PlayerMovementController>(true) ||
                template.GetComponentInChildren<Reinforce.Movement.PlayerKeyboardInput>(true) ||
                template.GetComponentInChildren<Reinforce.Movement.PlayerAgentInputBridge>(true) ||
                template.GetComponentInChildren<Reinforce.Integration.PlayerShotActor>(true) ||
                template.GetComponentInChildren<Reinforce.Integration.PlayerCombatIntegration>(true) ||
                template.GetComponentInChildren<ShootingWeapon>(true) ||
                template.GetComponentInChildren<Reinforcement.Shooting.Demo.TrialVision>(true))
            {
                Debug.LogError("F8 requires an inactive manual template with only the manual movement, hit actor and weapon.", template);
                return false;
            }

#if UNITY_EDITOR
            if (UnityEditor.PrefabUtility.IsPartOfPrefabInstance(template))
            {
                Debug.LogError("The F8 template must be an independent scene object.", template);
                return false;
            }
#endif
            return true;
        }

        private void StartManualTest()
        {
            if ((Academy.IsInitialized && Academy.Instance.IsCommunicatorOn) ||
                !_combatantTemplate || !_testCamera || !ValidateTemplate())
                return;

            _combat = Instantiate(_combatantTemplate, _combatantTemplate.transform.parent, false);
            _combat.name = "Manual Test Combatant";
            _yaw = _combat.transform.eulerAngles.y;
            _pitch = 24f;
            _episode = 1;

            _restoreOverview = _overviewCamera && _overviewCamera.enabled;
            if (_overviewCamera)
                _overviewCamera.enabled = false;
            UpdateCamera();
            _testCamera.gameObject.SetActive(true);

            _combat.gameObject.SetActive(true);
            _movement = _combat.GetComponent<ArenaManualMovement>();
            _ladder = _combat.GetComponent<ArenaCharacterLadder>();
            var spawns = GetComponent<ArenaSpawnManager>();
            if (spawns && !spawns.LearningControlled)
            {
                _participantA = new ManualParticipant(spawns.CombatantA);
                _participantB = new ManualParticipant(spawns.CombatantB);
            }
            _combat.Configure(GetComponentsInChildren<ShotActor>());
            _tuning ??= new ArenaManualTuning(_combatantTemplate);
            _tuning.Apply(_movement, _combat);
        }

        private void StopManualTest()
        {
            if (_combat)
            {

                _combat.gameObject.SetActive(false);
                Destroy(_combat.gameObject);
                _combat = null;
                _movement = null;
                _tuningOpen = false;
                _ladder = null;
            }

            _participantA.Restore();
            _participantB.Restore();
            _participantA = default;
            _participantB = default;

            if (_testCamera)
                _testCamera.gameObject.SetActive(false);
            if (_restoreOverview && _overviewCamera)
                _overviewCamera.enabled = true;
            _restoreOverview = false;
        }

        private void UpdateTuning()
        {
#if ENABLE_INPUT_SYSTEM
            var keyboard = Keyboard.current;
            if (keyboard == null)
                return;
            int row = (keyboard.downArrowKey.wasPressedThisFrame ? 1 : 0) -
                (keyboard.upArrowKey.wasPressedThisFrame ? 1 : 0);
            int change = (keyboard.rightArrowKey.wasPressedThisFrame ? 1 : 0) -
                (keyboard.leftArrowKey.wasPressedThisFrame ? 1 : 0);
            bool largeStep = keyboard.shiftKey.isPressed;
            bool defaults = keyboard.homeKey.wasPressedThisFrame;
#else
            int row = (Input.GetKeyDown(KeyCode.DownArrow) ? 1 : 0) -
                (Input.GetKeyDown(KeyCode.UpArrow) ? 1 : 0);
            int change = (Input.GetKeyDown(KeyCode.RightArrow) ? 1 : 0) -
                (Input.GetKeyDown(KeyCode.LeftArrow) ? 1 : 0);
            bool largeStep = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool defaults = Input.GetKeyDown(KeyCode.Home);
#endif
            if (row != 0)
                _tuning.Select(row);

            if (defaults)
                _tuning.RestoreDefaults();
            else if (change != 0)
                _tuning.Adjust(change, largeStep);
            else
                return;

            _tuning.Apply(_movement, _combat);
        }

        private void OnGUI()
        {
            if (_tuningOpen)
                _tuning.Draw();
        }

        private void LateUpdate()
        {
            if (_combat)
                UpdateCamera();
        }

        private void UpdateCamera()
        {
            Vector3 focus = _combat.transform.position + Vector3.up * (_movement && _movement.IsCrouched ? .85f : 1.2f);
            Quaternion rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 offset = rotation * Vector3.back * CameraDistance;
            if (ArenaCoverQuery.TryGetOccluder(gameObject.scene, focus, focus + offset, out _, out RaycastHit hit))
                offset = offset.normalized * Mathf.Max(.1f, hit.distance - .18f);

            _testCamera.transform.SetPositionAndRotation(focus + offset, rotation);
        }

        private static bool IsOrbiting()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current?.rightButton.isPressed == true;
#else
            return Input.GetMouseButton(1);
#endif
        }

        private readonly struct ManualParticipant
        {
            private readonly PlayerCombatIntegration _actor;
            private readonly ArenaDuelBot _bot;
            private readonly bool _wasEnabled;

            internal ManualParticipant(PlayerCombatIntegration actor)
            {
                _actor = actor;
                _bot = actor ? actor.GetComponent<ArenaDuelBot>() : null;
                _wasEnabled = _bot && _bot.enabled;
                if (_wasEnabled)
                    _bot.enabled = false;
                if (_actor)
                    _actor.SetLearningControl(true);
            }

            internal void Restore()
            {
                if (_actor)
                    _actor.SetLearningControl(false);
                if (_bot)
                    _bot.enabled = _wasEnabled;
            }
        }

        private void OnDisable()
        {
            if (Application.isPlaying && _combat)
                StopManualTest();
        }
    }
}
