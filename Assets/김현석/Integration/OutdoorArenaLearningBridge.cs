using Reinforce.Decision;
using Reinforce.Integration;
using Reinforce.Movement;
using Reinforce.Training;
using ReinProject.Landscape;
using UnityEngine;

namespace Reinforce.LearningIntegration
{
    public sealed class OutdoorArenaLearningBridge : LearningBridge
    {
        private PlayerCombatIntegration combatant;
        private ArenaEnvironment arena;
        private LearningSettings settings;
        private ArenaMagneticZone zone;
        private bool navigationOnly;
        private DecisionAction action;
        public DecisionAction LastAction => action;
        public override bool IsReady => combatant && arena && arena.IsReady && settings &&
            combatant.LearningControlled && combatant.IsMovementReady && combatant.IsWeaponReady;

        public void Configure(PlayerCombatIntegration source, ArenaEnvironment environment, LearningSettings configuration, bool onlyNavigation)
        {
            combatant = source;
            arena = environment;
            zone = environment.GetComponent<ArenaMagneticZone>();
            settings = configuration;
            navigationOnly = onlyNavigation;
        }

        public override bool TryReadObservation(out ObservationFrame frame)
        {
            frame = default;
            if (!IsReady) return false;
            var distances = Vector4.one * settings.coverSensorRange;
            Vector3 origin = combatant.Actor.AimPoint;
            Vector3 forward = combatant.transform.forward;
            Vector3 right = combatant.transform.right;
            for (int i = 0; i < 4; i++)
            {
                Vector3 direction = i == 0 ? forward : i == 1 ? right : i == 2 ? -forward : -right;
                if (ArenaCoverQuery.TryGetOccluder(gameObject.scene, origin, origin + direction * settings.coverSensorRange,
                    out _, out var hit)) distances[i] = hit.distance;
            }
            bool visible = !navigationOnly && combatant.HasTarget && combatant.Weapon.Target.Alive;
            frame = new ObservationFrame
            {
                Health = combatant.Actor.Health, MaximumHealth = combatant.Actor.MaxHealth,
                PlanarSpeed = Vector3.ProjectOnPlane(combatant.Velocity, Vector3.up).magnitude,
                MaximumSpeed = combatant.MaximumSpeed, CoverDistances = distances,
                CoverSensorRange = settings.coverSensorRange, HasTarget = visible,
                TargetLocalPosition = visible ? combatant.transform.InverseTransformPoint(combatant.TargetAimPoint) : Vector3.zero,
                DetectionRange = combatant.MaxDetectionRange,
                IsCrouching = combatant.Posture == PostureState.Crouching,
                CanFire = !navigationOnly && combatant.CanFire, CurrentAccuracy = combatant.CurrentAccuracy,
                ZoneEnabled = zone && zone.ZoneEnabled,
                ZoneLocalCenter = zone ? combatant.transform.InverseTransformDirection(zone.ZoneCenter - combatant.transform.position) : Vector3.zero,
                ZoneInitialRadius = zone ? zone.InitialRadius : 0f,
                ZoneRadius = zone ? zone.CurrentRadius : 0f,
                ZoneTargetRadius = zone ? zone.TargetRadius : 0f,
                ZonePhaseRemainingSeconds = zone ? zone.PhaseRemainingSeconds : 0f,
                ZonePhaseDurationSeconds = zone ? zone.PhaseDurationSeconds : 0f,
                ZoneShrinking = zone && zone.IsShrinking,
                ZoneOutside = zone && zone.IsOutside(combatant.transform.position)
            };
            return true;
        }

        public override void ApplyAction(DecisionAction value) => action = value;

        public void StepMovement(int? turnOverride = null)
        {
            combatant.Movement.StepLearningInput(new MovementInputData
            {
                MoveVector = action.Move, IsSprint = action.Sprint, IsCrouch = action.Crouch,
                IsFire = action.Fire, LookDirection = combatant.transform.forward
            }, turnOverride ?? action.Turn, settings.turnDegreesPerSecond);
        }

        public override void ResetForEpisode(int episodeId)
        {
            if (!IsReady || combatant.CurrentEpisodeId != episodeId)
                throw new System.InvalidOperationException("Arena must reset both participants before starting the learning episode.");
            action = default;
        }
    }
}
