using System;
using System.Collections.Generic;
using Reinforce.Decision;
using Reinforce.Integration;
using Reinforce.Training;
using Reinforcement.Shooting;
using Reinforcement.Shooting.Demo;
using ReinProject.Landscape;
using Unity.AI.Navigation;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using UnityEngine;
using UnityEngine.AI;

namespace Reinforce.LearningIntegration
{
    [DisallowMultipleComponent]
    public sealed class TeamArenaSession : MonoBehaviour
    {
        public ArenaEnvironment environment;
        public ArenaMagneticZone zone;
        public NavMeshSurface surface;
        public Transform flag;
        public GameObject combatantPrefab;
        public Vector3[] trainingSpawns, evaluationSpawns, combatSpawns, combatEvaluationSpawns;
        private TeamTrainingWorld world;
        private LearningSettings settings;
        private Vector3[] demoSpawns;
        private readonly PlayerCombatIntegration[] bodies = new PlayerCombatIntegration[6];
        private readonly TeamFrozenWorker[] workers = new TeamFrozenWorker[6];
        private readonly TeamTacticsAgent[] agents = new TeamTacticsAgent[6];
        private readonly OutdoorArenaLearningBridge[] bridges = new OutdoorArenaLearningBridge[6];
        private readonly TeamCommandExecutor[] executors = new TeamCommandExecutor[6];
        private readonly SimpleMultiAgentGroup[] groups = { new SimpleMultiAgentGroup(), new SimpleMultiAgentGroup() };
        private readonly bool[,] visible = new bool[6, 3];
        private readonly bool[] disabled = new bool[6];
        private readonly float[] maximumHealth = new float[6], sentRewards = new float[2], outside = new float[6];
        private readonly int[] commands = new int[10];
        private readonly int[] supportCombatTransitions = new int[2];
        private readonly bool[] startedInside = new bool[6], zoneDeaths = new bool[6];
        private readonly float[] firstEntry = new float[6];
        private readonly bool[] rallyInTransit = new bool[6];
        private readonly Vector3?[] combatCoverTargets = new Vector3?[6];
        private readonly float[] rallyTransitSeconds = new float[2], rallyTransitDamage = new float[2];
        private readonly float[] survival = new float[6];
        private readonly int[] shotCounts = new int[6], hitCounts = new int[6];
        private readonly HashSet<(int, int)> shotKeys = new HashSet<(int, int)>();
        private DuelMetrics[] pairMetrics;
        private double nextCoverSample;
        private ShotActor[] zoneActors;
        private TeamRewardLedger ledger;
        private Bounds bounds;
        private NavMeshQueryFilter filter;
        private int episode, tick, arenaIndex, spawnPair, candidateTeam;
        private float spawnScale;
        private int zoneStartOffsetSeconds;
        private float zoneStartRadius;
        private ZoneStartMode zoneStartMode;
        private double elapsed;
        private bool initialized, running, disposed;
        public double Elapsed => elapsed;
        internal int RoundNumber => episode;
        public int CompletedRounds { get; private set; }
        public int ArenaIndex => arenaIndex;
        public TeamCaptureControl DemoCapture { get; private set; }

        public void Initialize(TeamTrainingWorld owner, int index)
        {
            world = owner; arenaIndex = index; settings = owner.workerSettings;
            if (!environment || !zone || !surface || !surface.navMeshData || !flag || !combatantPrefab ||
                trainingSpawns == null || trainingSpawns.Length < 12 || trainingSpawns.Length % 2 != 0 ||
                evaluationSpawns == null || evaluationSpawns.Length < 4 || evaluationSpawns.Length % 2 != 0 ||
                combatSpawns?.Length != 12 || combatEvaluationSpawns?.Length != 12)
                throw new InvalidOperationException($"Arena {index}: missing geometry, navigation, model or spawn pairs.");
            if (!environment.TryPrepare(2f, 0.5f, out string failure)) throw new InvalidOperationException(failure);
            if (owner.IsDemo)
            {
                if (!environment.TryGetSpawn(ArenaSpawnSlot.A, out var spawnA) ||
                    !environment.TryGetSpawn(ArenaSpawnSlot.B, out var spawnB))
                    throw new InvalidOperationException("The demo needs the arena's A and B spawn markers.");
                demoSpawns = new[] { transform.InverseTransformPoint(spawnA.position), transform.InverseTransformPoint(spawnB.position) };
                DemoCapture = new TeamCaptureControl();
            }
            bounds = environment.TerrainCollider.bounds;
            if (bounds.size.x + 100f >= TeamTactics.ArenaSpacing || bounds.size.z + 100f >= TeamTactics.ArenaSpacing)
                throw new InvalidOperationException("Arena spacing must exceed terrain bounds plus sight/shot margin.");
            filter = new NavMeshQueryFilter { agentTypeID = surface.agentTypeID, areaMask = NavMesh.AllAreas };
            zone.LearningControlled = true;
            zone.ZoneEnabled = world.lesson >= TeamLesson.Zone;
            if ((zone.ZoneCenter - new Vector3(flag.position.x, zone.ZoneCenter.y, flag.position.z)).sqrMagnitude > 0.01f)
                throw new InvalidOperationException("Each arena's zone center must follow its own flag, including the grid offset.");
            for (int i = 0; i < 6; i++) CreateParticipant(i);
            zoneActors = new ShotActor[6];
            for (int i = 0; i < 6; i++) zoneActors[i] = bodies[i].Actor;
            for (int i = 0; i < 6; i++)
            {
                int opponent = i < 3 ? 3 : 0;
                bodies[i].SetOpponents(zoneActors[opponent], zoneActors[opponent + 1], zoneActors[opponent + 2]);
                bodies[i].Weapon.ShotResolved += RecordShot;
            }
            zone.DamageApplied += RecordZone;
            var boundary = new GameObject("Rally Radius 10m");
            boundary.transform.SetParent(transform, false);
            boundary.AddComponent<CapturePointVisual>().Configure(flag, environment.TerrainCollider);
            initialized = true;
        }

        private void CreateParticipant(int slot)
        {
            // Construct agents while inactive so their policy sees the complete behavior contract on first enable.
            var root = new GameObject($"Team {(slot < 3 ? "A" : "B")} Member {slot % 3 + 1}");
            root.SetActive(false); root.transform.SetParent(transform, false);
            var body = Instantiate(combatantPrefab, root.transform).GetComponent<PlayerCombatIntegration>();
            if (!body) throw new InvalidOperationException("Combatant prefab has no integration component.");
            body.gameObject.SetActive(true);
            root.SetActive(true);
            bodies[slot] = body;
            body.SetLearningControl(true);
            body.InitializeRig();
            body.Actor.SetIdentity(arenaIndex * 6 + slot + 1, arenaIndex * 2 + slot / 3 + 1);
            body.ShootingSettings.useDynamicAccuracy = true;
            body.ShootingSettings.reactionDelay = settings.reactionDelay;
            maximumHealth[slot] = body.Actor.MaxHealth;
            bridges[slot] = body.gameObject.AddComponent<OutdoorArenaLearningBridge>();
            bridges[slot].Configure(body, environment, settings, false);

            var workerObject = new GameObject("Frozen Zone PPO"); workerObject.SetActive(false);
            workerObject.transform.SetParent(body.transform, false);
            var workerBehavior = workerObject.AddComponent<BehaviorParameters>();
            workerBehavior.BehaviorName = "FrozenZoneWorker";
            workerBehavior.BrainParameters.VectorObservationSize = ObservationFrame.Size;
            workerBehavior.BrainParameters.NumStackedVectorObservations = 1;
            workerBehavior.BrainParameters.ActionSpec = ActionSpec.MakeDiscrete(5, 3, 2, 3);
            workerBehavior.Model = world.workerModel;
            workerBehavior.InferenceDevice = InferenceDevice.Burst;
            workerBehavior.BehaviorType = BehaviorType.InferenceOnly;
            workers[slot] = workerObject.AddComponent<TeamFrozenWorker>();
            workers[slot].Bridge = bridges[slot];
            workerObject.SetActive(true);

            var upperObject = new GameObject("MA-POCA Tactics"); upperObject.SetActive(false);
            upperObject.transform.SetParent(body.transform, false);
            var behavior = upperObject.AddComponent<BehaviorParameters>();
            behavior.BehaviorName = TeamTactics.Behavior;
            behavior.TeamId = slot / 3;
            behavior.BrainParameters.VectorObservationSize = TeamTactics.Observations;
            behavior.BrainParameters.NumStackedVectorObservations = 1;
            behavior.BrainParameters.ActionSpec = ActionSpec.MakeDiscrete(TeamTactics.Commands);
            ConfigurePolicy(behavior, slot / 3, 0);
            agents[slot] = upperObject.AddComponent<TeamTacticsAgent>();
            agents[slot].Arena = this; agents[slot].Slot = slot;
            upperObject.SetActive(true);
            root.SetActive(true);
            executors[slot] = new TeamCommandExecutor(body, surface.agentTypeID, bounds, world.IsDemo);
        }

        private void ConfigurePolicy(BehaviorParameters behavior, int team, int candidate)
        {
            if (world.evaluation)
            {
                var model = team == candidate ? world.candidateModel : world.opponentModel;
                // Each setter reloads the policy, so never clear the model while in InferenceOnly.
                if (!model && behavior.BehaviorType != BehaviorType.HeuristicOnly)
                    behavior.BehaviorType = BehaviorType.HeuristicOnly;
                if (behavior.InferenceDevice != InferenceDevice.Burst)
                    behavior.InferenceDevice = InferenceDevice.Burst;
                if (behavior.Model != model)
                    behavior.Model = model;
                if (model && behavior.BehaviorType != BehaviorType.InferenceOnly)
                    behavior.BehaviorType = BehaviorType.InferenceOnly;
            }
            else behavior.BehaviorType = team == 0 || world.lesson == TeamLesson.SelfPlay ? BehaviorType.Default : BehaviorType.HeuristicOnly;
        }

        public void BeginIfNeeded()
        {
            if (running || !initialized) return;
            bool pairedEvaluation = world.evaluation && !world.IsDemo;
            if (pairedEvaluation && CompletedRounds >= world.evaluationRounds) return;
            episode++; tick = 0; elapsed = 0;
            DemoCapture?.Reset();
            nextCoverSample = 0; shotKeys.Clear();
            Array.Clear(survival, 0, 6); Array.Clear(shotCounts, 0, 6); Array.Clear(hitCounts, 0, 6);
            candidateTeam = pairedEvaluation ? CompletedRounds % 2 : 0;
            Array.Clear(sentRewards, 0, 2); Array.Clear(outside, 0, 6); Array.Clear(commands, 0, 10);
            Array.Clear(rallyInTransit, 0, 6);
            Array.Clear(rallyTransitSeconds, 0, 2); Array.Clear(rallyTransitDamage, 0, 2);
            Array.Clear(supportCombatTransitions, 0, 2);
            Array.Clear(zoneDeaths, 0, 6);
            Array.Clear(visible, 0, visible.Length);
            foreach (var group in groups) group.Dispose();
            for (int i = 0; i < 6; i++)
            {
                agents[i].Running = workers[i].Running = false;
                // Do not disable surviving Agents after EndGroupEpisode: that would emit extra zero-step episodes.
                bodies[i].Actor.Capsule.enabled = false;
                bodies[i].Movement.CharController.enabled = false;
            }
            Physics.SyncTransforms();
            var spawns = world.lesson == TeamLesson.Combat
                ? (world.evaluation ? combatEvaluationSpawns : combatSpawns)
                : (world.evaluation ? evaluationSpawns : trainingSpawns);
            if (world.IsDemo) spawns = demoSpawns;
            int pairCount = spawns.Length / 2;
            // Each evaluation pair is repeated with candidate sides swapped and exactly the same simulation seed.
            int schedule = pairedEvaluation ? CompletedRounds / 2 : CompletedRounds + arenaIndex;
            spawnPair = schedule % pairCount;
            int cycle = schedule / pairCount;
            bool flip = !world.evaluation && cycle % 2 == 1;
            spawnScale = world.lesson == TeamLesson.Tactics ? TeamTactics.TacticsSpawnScale(spawnPair, cycle, world.evaluation) : 1f;
            Vector3[] positions = ResolveSpawns(spawns, spawnPair, flip, schedule, spawnScale);
            zoneStartMode = world.lesson == TeamLesson.Zone
                ? TeamTactics.ZoneStart(spawnPair, cycle, world.evaluation, world.zonePressureEvaluation)
                : ZoneStartMode.Standard;
            PrepareZone(positions, zoneStartMode);
            for (int i = 0; i < 6; i++)
            {
                var body = bodies[i];
                Vector3 toward = Vector3.ProjectOnPlane(flag.position - positions[i], Vector3.up);
                body.SetSpawnPose(new Pose(positions[i], Quaternion.LookRotation(toward.normalized)));
                body.transform.parent.gameObject.SetActive(true);
                body.ResetCombatEpisode(episode, unchecked(world.seed + arenaIndex * 100003 + schedule * 101 + i));
                body.Actor.Capsule.enabled = true;
                body.Movement.CharController.enabled = true;
                agents[i].gameObject.SetActive(true);
                workers[i].gameObject.SetActive(true);
                if (world.evaluation) ConfigurePolicy(agents[i].GetComponent<BehaviorParameters>(), i / 3, candidateTeam);
                agents[i].ResetForRound(); workers[i].ResetForRound();
                executors[i].Reset(); disabled[i] = false;
                startedInside[i] = Vector3.ProjectOnPlane(body.Position - flag.position, Vector3.up).magnitude <= CapturePointRound.Radius;
                firstEntry[i] = -1f;
                groups[i / 3].RegisterAgent(agents[i]);
                agents[i].Running = workers[i].Running = true;
            }
            if (world.evaluation)
            {
                pairMetrics = new DuelMetrics[9];
                for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++)
                {
                    var metrics = pairMetrics[a * 3 + b] = new DuelMetrics();
                    metrics.Begin(episode, bodies[a].Actor.ActorId, bodies[b + 3].Actor.ActorId);
                }
            }
            ledger = new TeamRewardLedger(episode, maximumHealth, Gap(0), Gap(1));
            Physics.SyncTransforms(); running = true;
        }

        private void PrepareZone(Vector3[] spawns, ZoneStartMode mode)
        {
            zone.ResetZone();
            zoneStartOffsetSeconds = 0;
            if (mode != ZoneStartMode.Standard)
            {
                float first = 0f, second = 0f;
                for (int i = 0; i < TeamTactics.Members; i++)
                {
                    first = Mathf.Max(first, Vector3.ProjectOnPlane(spawns[i] - zone.ZoneCenter, Vector3.up).magnitude);
                    second = Mathf.Max(second, Vector3.ProjectOnPlane(spawns[i + TeamTactics.Members] - zone.ZoneCenter, Vector3.up).magnitude);
                }
                bool recovery = mode == ZoneStartMode.Recovery;
                // Assign the farther spawn to the learning team so recovery always provides exposure.
                if (recovery && second > first)
                    for (int i = 0; i < TeamTactics.Members; i++)
                        (spawns[i], spawns[i + TeamTactics.Members]) = (spawns[i + TeamTactics.Members], spawns[i]);
                float outermost = Mathf.Max(first, second);
                float startRadius = outermost + (recovery ? -3f : 2f);
                // Advance the ring without applying damage before the round begins.
                while (zone.CurrentRadius > startRadius && !zone.IsCompleted && zoneStartOffsetSeconds < TeamTactics.MatchSeconds)
                {
                    zoneStartOffsetSeconds++;
                    zone.StepSimulation(1f, episode, zoneStartOffsetSeconds, Array.Empty<ShotActor>());
                }
                float minimumRadius = recovery ? outermost - 4f : outermost;
                if (zone.CurrentRadius > startRadius || zone.CurrentRadius < minimumRadius)
                    throw new InvalidOperationException($"Arena {arenaIndex} has no valid {mode} start for these spawns.");
            }
            zoneStartRadius = zone.ZoneEnabled ? zone.CurrentRadius : 0f;
        }

        private Vector3[] ResolveSpawns(Vector3[] source, int pair, bool flip, int schedule, float distanceScale)
        {
            var result = new Vector3[6];
            for (int team = 0; team < 2; team++)
            {
                Vector3 anchor = transform.TransformPoint(source[pair * 2 + (flip ? 1 - team : team)]);
                if (distanceScale < 1f) anchor = Vector3.Lerp(flag.position, anchor, distanceScale);
                for (int member = 0; member < 3; member++)
                {
                    bool found = false;
                    for (int attempt = 0; attempt < 48; attempt++)
                    {
                        float angle = (member * 120 + attempt * 137 + schedule * 47) * Mathf.Deg2Rad;
                        float radius = 1.5f + attempt / 12 * 1.5f;
                        Vector3 desired = anchor + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius;
                        if (distanceScale < 1f) desired.y = GroundHeight(desired);
                        if (!NavMesh.SamplePosition(desired, out var hit, 2f, filter) || !Inside(hit.position)) continue;
                        Vector3 point = hit.position;
                        bool overlaps = false;
                        for (int k = 0; k < team * 3 + member; k++)
                            if (Vector3.ProjectOnPlane(point - result[k], Vector3.up).magnitude < 1.6f) overlaps = true;
                        if (overlaps || Physics.CheckCapsule(point + Vector3.up * 0.6f, point + Vector3.up * 1.5f,
                            0.48f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                        var path = new NavMeshPath();
                        if (!NavMesh.CalculatePath(point, flag.position, filter, path) || path.status != NavMeshPathStatus.PathComplete) continue;
                        result[team * 3 + member] = point; found = true; break;
                    }
                    if (!found) throw new InvalidOperationException($"Arena {arenaIndex}, pair {pair}: no safe spawn for team {team}, member {member}.");
                }
            }
            return result;
        }

        // Geometry validation in Edit Mode creates no Agents and executes no policy/inference.
        public Vector3[] ValidateSpawnLayout(int pair, bool heldout, int schedule, TeamLesson lesson)
        {
            bounds = environment.TerrainCollider.bounds;
            filter = new NavMeshQueryFilter { agentTypeID = surface.agentTypeID, areaMask = NavMesh.AllAreas };
            var source = lesson == TeamLesson.Combat ? (heldout ? combatEvaluationSpawns : combatSpawns) : (heldout ? evaluationSpawns : trainingSpawns);
            int cycle = schedule / (source.Length / 2);
            float scale = lesson == TeamLesson.Tactics ? TeamTactics.TacticsSpawnScale(pair, cycle, heldout) : 1f;
            Vector3[] positions = ResolveSpawns(source, pair, !heldout && cycle % 2 == 1, schedule, scale);
            if (lesson == TeamLesson.Zone)
            {
                ZoneStartMode mode = TeamTactics.ZoneStart(pair, cycle, heldout, true);
                PrepareZone(positions, mode);
                if (mode != ZoneStartMode.Standard && zoneStartOffsetSeconds <= 0)
                    throw new InvalidOperationException("Zone pressure validation did not advance the ring.");
                if (mode == ZoneStartMode.Recovery && Array.FindIndex(positions, 0, TeamTactics.Members, zone.IsOutside) < 0)
                    throw new InvalidOperationException("The learning team must start partly outside in Zone recovery.");
                zone.ResetZone();
            }
            return positions;
        }

        public int ValidateRallyCover(int schedule)
        {
            var positions = ValidateSpawnLayout(schedule % (evaluationSpawns.Length / 2), true, schedule, TeamLesson.SelfPlay);
            var path = new NavMeshPath();
            int detours = 0;
            foreach (Vector3 position in positions)
            {
                if (!TeamRallyRoute.TryPath(position, flag.position, filter, bounds.min, bounds.max, path, out var corners))
                    throw new InvalidOperationException("Evaluation spawn needs a direct fallback route.");
                if (TeamRallyRoute.Find(corners, flag.position, CapturePointRound.Radius, filter, bounds.min, bounds.max,
                    gameObject.scene).HasValue) detours++;
            }
            return detours;
        }

        public (int moves, int alternatives) ValidateCombatCover()
        {
            var arenaBounds = environment.TerrainCollider.bounds;
            var query = new NavMeshQueryFilter { agentTypeID = surface.agentTypeID, areaMask = NavMesh.AllAreas };
            zone.ResetZone();
            int moves = 0, alternatives = 0;
            for (int radius = 8; radius <= 32; radius += 8)
                for (int i = 0; i < 16; i++)
                {
                    float angle = i * Mathf.PI / 8f;
                    Vector3 sample = flag.position + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius;
                    sample.y = GroundHeight(sample);
                    if (!NavMesh.SamplePosition(sample, out var start, 1.5f, query)) continue;
                    Vector3 observer = flag.position + Vector3.up * 1.55f;
                    Vector3? first = TeamCombatCover.Find(start.position, observer, zone, query,
                        arenaBounds.min, arenaBounds.max, gameObject.scene);
                    if (!first.HasValue) continue;

                    Vector3? recent = TeamCombatCover.Find(start.position, observer, zone, query,
                        arenaBounds.min, arenaBounds.max, gameObject.scene, first, 6d);
                    Vector3? expired = TeamCombatCover.Find(start.position, observer, zone, query,
                        arenaBounds.min, arenaBounds.max, gameObject.scene, first, 12d);
                    if (!recent.HasValue || expired != first)
                        throw new InvalidOperationException("A recent cover remains available and its revisit cost expires.");
                    moves++;
                    if (recent != first) alternatives++;
                }
            return (moves, alternatives);
        }

        private float GroundHeight(Vector3 position)
        {
            var terrain = environment.TerrainCollider;
            Vector3 local = position - terrain.transform.position;
            Vector3 size = terrain.terrainData.size;
            return terrain.transform.position.y + terrain.terrainData.GetInterpolatedHeight(
                Mathf.Clamp01(local.x / size.x), Mathf.Clamp01(local.z / size.z));
        }

        private bool Inside(Vector3 point) => point.x >= bounds.min.x && point.x <= bounds.max.x && point.z >= bounds.min.z && point.z <= bounds.max.z;

        public void PrepareDecisions()
        {
            if (!running) return;
            int upperPeriod = Mathf.Max(1, Mathf.RoundToInt(TeamTactics.DecisionSeconds / Time.fixedDeltaTime));
            if (tick % upperPeriod == 0) RefreshVision();
            for (int i = 0; i < 6; i++)
            {
                if (!bodies[i].Actor.Alive) continue;
                if (tick % settings.decisionPeriod == 0) workers[i].RequestDecision();
                if (tick % upperPeriod == 0) agents[i].RequestDecision();
            }
        }

        public void Move()
        {
            if (!running) return;
            bool useCombatManeuvers = world.combatCoverEvaluation || world.IsDemo;
            if (useCombatManeuvers)
                for (int i = 0; i < combatCoverTargets.Length; i++)
                    combatCoverTargets[i] = HasLiveTarget(i) ? bodies[i].TargetAimPoint : null;
            for (int i = 0; i < 6; i++)
            {
                if (!bodies[i].Actor.Alive) continue;
                TeamCommand command = agents[i].Command;
                if (!CommandAllowed(i, command, out bool interruptedSupport)) command = TeamCommand.Autonomous;
                if (interruptedSupport)
                {
                    agents[i].SetCommand(TeamCommand.Autonomous);
                    supportCombatTransitions[i / 3]++;
                }
                Vector3 goal = flag.position; float arrival = CapturePointRound.Radius;
                if (TeamTactics.IsSupport(command))
                {
                    goal = bodies[i / 3 * 3 + TeamTactics.Ally(i % 3, command == TeamCommand.SupportFirst ? 0 : 1)].Position;
                    arrival = TeamTactics.SupportMeters;
                }
                else if (command == TeamCommand.Retreat)
                {
                    // The flag route is checked at spawn; the retreat gate releases movement after reaching the safe interior.
                    arrival = 2f;
                }
                int team = i / 3;
                var executor = executors[i];
                DecisionAction worker = workers[i].Action;
                DecisionAction action;
                if (useCombatManeuvers &&
                    executor.TryCombatManeuver(command, worker, combatCoverTargets[i], zone, elapsed, world.combatCoverEvaluation,
                        world.IsDemo && CanStartFlank(i), out action))
                    command = TeamCommand.Autonomous;
                else
                    action = executor.Execute(command, worker, goal, arrival, elapsed, world.UsesCoverRally(team == candidateTeam));
                rallyInTransit[i] = command == TeamCommand.Rally && !executor.Arrived;
                if (rallyInTransit[i]) rallyTransitSeconds[team] += Time.fixedDeltaTime;
                bridges[i].ApplyAction(action);
                bridges[i].StepMovement(world.IsDemo ? executor.ResolveDemoTurn(action.Turn, elapsed) : null);
                commands[team * 5 + (int)command]++;
            }
        }

        private bool CanStartFlank(int slot)
        {
            int first = slot / TeamTactics.Members * TeamTactics.Members;
            bool allyAlive = false;
            for (int i = first; i < first + TeamTactics.Members; i++)
            {
                if (i == slot || !bodies[i].Actor.Alive) continue;
                if (executors[i].IsFlanking) return false;
                allyAlive = true;
            }
            return allyAlive;
        }

        private void OnDrawGizmos()
        {
            if (!running || !world || (!world.combatCoverEvaluation && !world.IsDemo)) return;
            Color previous = Gizmos.color;
            Gizmos.color = Color.cyan;
            for (int i = 0; i < executors.Length; i++)
            {
                if (executors[i].CombatCoverGoal is not Vector3 goal || !bodies[i].Actor.Alive) continue;
                Gizmos.DrawLine(bodies[i].Position + Vector3.up * 0.15f, goal + Vector3.up * 0.15f);
                Gizmos.DrawWireSphere(goal + Vector3.up * 0.25f, 0.4f);
            }
            Gizmos.color = previous;
        }

        public void CompleteStep()
        {
            if (!running) return;
            double time = elapsed + Time.fixedDeltaTime;
            // Rotate initiative over all six actors; no team always gets the first hitscan.
            int first = (tick + episode + arenaIndex) % 6;
            for (int k = 0; k < 6; k++) bodies[(first + k) % 6].StepLearningCombat(episode, tick, time);
            zone.StepSimulation(Time.fixedDeltaTime, episode, time, zoneActors);
            elapsed = time; tick++;
            var health = new float[6];
            int firstOutside = 0, secondOutside = 0;
            for (int i = 0; i < 6; i++)
            {
                health[i] = bodies[i].Actor.Health;
                if (!disabled[i]) survival[i] = (float)elapsed;
                if (bodies[i].Actor.Alive && zone.IsOutside(bodies[i].Position))
                {
                    outside[i] += Time.fixedDeltaTime;
                    if (i < TeamTactics.Members) firstOutside++; else secondOutside++;
                }
                if (!startedInside[i] && firstEntry[i] < 0 && bodies[i].Actor.Alive &&
                    Vector3.ProjectOnPlane(bodies[i].Position - flag.position, Vector3.up).magnitude <= CapturePointRound.Radius)
                    firstEntry[i] = (float)elapsed;
            }
            DemoCapture?.Step(Gap(0) == 0f, Gap(1) == 0f, Time.fixedDeltaTime);
            if (world.lesson == TeamLesson.Zone && !world.evaluation)
            {
                ledger.PenalizeZoneExposure(0, firstOutside * Time.fixedDeltaTime);
                ledger.PenalizeZoneExposure(1, secondOutside * Time.fixedDeltaTime);
            }
            if (pairMetrics != null && elapsed + 0.00001 >= nextCoverSample)
            {
                for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++)
                {
                    pairMetrics[a * 3 + b].SampleCover(0, elapsed, IsCovered(a, b + 3), settings);
                    pairMetrics[a * 3 + b].SampleCover(1, elapsed, IsCovered(b + 3, a), settings);
                }
                nextCoverSample = elapsed + settings.coverSampleSeconds;
            }
            if (world.lesson == TeamLesson.Tactics)
            {
                for (int i = 0; i < 6; i++)
                    if (bodies[i].Actor.Alive && HasLiveTarget(i)) ledger.ObserveContact(i / 3);
                for (int team = 0; team < 2; team++) ledger.Approach(team, Gap(team));
            }
            var outcome = DemoCapture?.ScoreOutcome ?? TeamOutcome.Running;
            if (outcome == TeamOutcome.Running) outcome = TeamTactics.Outcome(health, maximumHealth, elapsed);
            bool newDeath = false;
            for (int i = 0; i < 6; i++) newDeath |= !disabled[i] && !bodies[i].Actor.Alive;
            // End/disable also collects observations, possibly between regular 0.5-second decisions.
            if (newDeath || outcome != TeamOutcome.Running) RefreshVision();
            if (outcome != TeamOutcome.Running) ledger.Finish(outcome);
            for (int team = 0; team < 2; team++)
            {
                groups[team].AddGroupReward(ledger.Rewards[team] - sentRewards[team]);
                sentRewards[team] = ledger.Rewards[team];
            }
            if (outcome != TeamOutcome.Running)
            {
                // Keep actors killed on this tick registered until terminal rewards have been sent.
                foreach (var group in groups) group.EndGroupEpisode();
                foreach (var worker in workers) if (worker.isActiveAndEnabled) worker.EndEpisode();
                running = false; CompletedRounds++;
                world.Record(new TeamRoundRecord
                {
                    arena = arenaIndex, episode = episode, seed = world.seed, spawnPair = spawnPair,
                    candidateTeam = candidateTeam, outcome = outcome.ToString(), seconds = elapsed, spawnScale = spawnScale,
                    zoneStartMode = zoneStartMode.ToString(), zoneExposurePenalty = (float[])ledger.ZoneExposurePenalty.Clone(),
                    zoneStartOffsetSeconds = zoneStartOffsetSeconds, zoneStartRadius = zoneStartRadius,
                    health = health, rewards = (float[])ledger.Rewards.Clone(),
                    combatDamage = (float[])ledger.CombatDamage.Clone(), zoneDamage = (float[])ledger.ZoneDamage.Clone(),
                    approachReward = (float[])ledger.ApproachReward.Clone(), outsideSeconds = (float[])outside.Clone(),
                    startedInside = (bool[])startedInside.Clone(), firstEntrySeconds = (float[])firstEntry.Clone(),
                    zoneDeaths = (bool[])zoneDeaths.Clone(),
                    survivalSeconds = (float[])survival.Clone(), shots = (int[])shotCounts.Clone(), actualHits = (int[])hitCounts.Clone(),
                    engagements = PairTotals(false), coverEngagements = PairTotals(true),
                    commandTicks = (int[])commands.Clone(), supportCombatTransitions = (int[])supportCombatTransitions.Clone(),
                    rallyTransitSeconds = (float[])rallyTransitSeconds.Clone(), rallyTransitDamage = (float[])rallyTransitDamage.Clone(),
                    rallyDetours = SumExecutors(e => e.RallyDetours),
                    combatCoverMoves = SumExecutors(e => e.CombatCoverMoves),
                    combatCoverArrivals = SumExecutors(e => e.CombatCoverArrivals),
                    combatCoverReselections = SumExecutors(e => e.CombatCoverReselections),
                    failedPlans = SumExecutors(e => e.FailedPlans), successfulPlans = SumExecutors(e => e.SuccessfulPlans)
                });
                foreach (var agent in agents) agent.Running = false;
                foreach (var worker in workers) worker.Running = false;
            }
            else
                for (int i = 0; i < 6; i++) if (!bodies[i].Actor.Alive && !disabled[i])
                {
                    disabled[i] = true;
                    agents[i].Running = workers[i].Running = false;
                    agents[i].gameObject.SetActive(false); workers[i].gameObject.SetActive(false);
                    bodies[i].Actor.Capsule.enabled = false;
                    bodies[i].Movement.CharController.enabled = false;
                }
        }

        private int[] SumExecutors(Func<TeamCommandExecutor, int> select)
        {
            var result = new int[2];
            for (int i = 0; i < 6; i++) result[i / 3] += select(executors[i]);
            return result;
        }

        private bool IsCovered(int player, int opponent)
        {
            if (!bodies[player].Actor.Alive || !bodies[opponent].Actor.Alive) return false;
            var query = bodies[opponent].Weapon.QueryShotLine(bodies[player].Actor.AimPoint, elapsed);
            return query.Valid && !query.OutOfRange && query.Contact.Kind == ContactKind.Obstacle &&
                environment.TryGetCover(query.Contact.Collider, out _);
        }

        private int[] PairTotals(bool covered)
        {
            var totals = new int[2];
            if (pairMetrics != null) foreach (var pair in pairMetrics)
                for (int team = 0; team < 2; team++) totals[team] += covered ? pair.Players[team].coverEngagements : pair.Players[team].engagements;
            return totals;
        }

        private float Gap(int team)
        {
            float distance = float.MaxValue;
            for (int i = team * 3; i < team * 3 + 3; i++)
                if (bodies[i].Actor.Alive) distance = Mathf.Min(distance, Vector3.ProjectOnPlane(bodies[i].Position - flag.position, Vector3.up).magnitude);
            return distance == float.MaxValue ? float.MaxValue : Mathf.Max(0, distance - CapturePointRound.Radius);
        }

        private void RefreshVision()
        {
            Array.Clear(visible, 0, visible.Length);
            for (int i = 0; i < 6; i++)
            {
                if (!bodies[i].Actor.Alive) continue;
                var frame = bodies[i].GetComponent<TrialVision>().Sample(episode, tick, bodies[i].ShootingSettings.mask);
                foreach (var target in frame.Candidates)
                    for (int enemy = 0; enemy < 3; enemy++)
                    {
                        int j = (i < 3 ? 3 : 0) + enemy;
                        if (target == bodies[j].Actor && Vector3.Distance(bodies[i].MuzzlePosition, target.AimPoint) <= bodies[i].EffectiveRange)
                            visible[i, enemy] = true;
                    }
            }
        }

        public bool CommandAllowed(int slot, TeamCommand command) => CommandAllowed(slot, command, out _);

        private bool CommandAllowed(int slot, TeamCommand command, out bool interruptedSupport)
        {
            interruptedSupport = false;
            if (command < TeamCommand.Autonomous || command > TeamCommand.Retreat) return false;
            if (command == TeamCommand.Retreat)
            {
                if (!zone.ZoneEnabled) return false;
                Vector3 offset = Vector3.ProjectOnPlane(bodies[slot].Position - zone.ZoneCenter, Vector3.up);
                return TeamTactics.CanRetreatFromZone(offset.sqrMagnitude, zone.CurrentRadius);
            }
            bool support = TeamTactics.IsSupport(command);
            if (TeamTactics.YieldsToCombat(world.lesson, command) && HasLiveTarget(slot))
            {
                interruptedSupport = support;
                return false;
            }
            if (!support) return true;
            return bodies[slot / 3 * 3 + TeamTactics.Ally(slot % 3, command == TeamCommand.SupportFirst ? 0 : 1)].Actor.Alive;
        }

        private bool HasLiveTarget(int slot) => bodies[slot].Weapon.Target is ShotActor target && target && target.Alive;

        public TeamCommand RuleCommand(int slot)
        {
            int team = slot / 3;
            if (world.evaluation && team != candidateTeam && world.opponentBaseline == TeamBaseline.Individual) return TeamCommand.Autonomous;
            if (world.evaluation && team == candidateTeam && world.candidateBaseline == TeamBaseline.Individual) return TeamCommand.Autonomous;
            if (zone.IsOutside(bodies[slot].Position)) return TeamCommand.Retreat;
            if (bodies[slot].HasTarget || world.lesson == TeamLesson.Combat) return TeamCommand.Autonomous;
            return TeamCommand.Rally;
        }

        public void WriteObservations(int slot, float[] result)
        {
            if (result.Length != TeamTactics.Observations) throw new ArgumentException("Wrong tactics observation shape.");
            workers[slot].Read(result);
            var self = bodies[slot]; int teamStart = slot / 3 * 3, cursor = 21;
            for (int ally = 0; ally < 2; ally++)
            {
                int j = teamStart + TeamTactics.Ally(slot % 3, ally);
                bool alive = bodies[j].Actor.Alive;
                result[cursor++] = alive ? 1 : 0;
                result[cursor++] = alive ? bodies[j].NormalizedHealth : 0;
                Vector3 relative = alive ? self.transform.InverseTransformPoint(bodies[j].Position) : Vector3.zero;
                result[cursor++] = Mathf.Clamp(relative.x / 256f, -1f, 1f);
                result[cursor++] = Mathf.Clamp(relative.z / 256f, -1f, 1f);
                for (int mode = 0; mode < 5; mode++) result[cursor++] = alive && (int)agents[j].Command == mode ? 1 : 0;
                bool hasTarget = false;
                for (int e = 0; e < 3; e++) hasTarget |= visible[j, e];
                result[cursor++] = alive && hasTarget ? 1 : 0;
            }
            for (int enemy = 0; enemy < 3; enemy++)
            {
                bool shared = false;
                for (int j = teamStart; j < teamStart + 3; j++) shared |= visible[j, enemy];
                result[cursor++] = visible[slot, enemy] ? 1 : 0;
                result[cursor++] = shared ? 1 : 0;
                Vector3 relative = shared ? self.transform.InverseTransformPoint(bodies[(slot < 3 ? 3 : 0) + enemy].Position) : Vector3.zero;
                result[cursor++] = Mathf.Clamp(relative.x / 256f, -1f, 1f);
                result[cursor++] = Mathf.Clamp(relative.z / 256f, -1f, 1f);
            }
            Vector3 objective = self.transform.InverseTransformPoint(flag.position);
            result[cursor++] = Mathf.Clamp(objective.x / 256f, -1f, 1f);
            result[cursor++] = Mathf.Clamp(objective.z / 256f, -1f, 1f);
            result[cursor++] = Vector3.ProjectOnPlane(flag.position - self.Position, Vector3.up).magnitude <= CapturePointRound.Radius ? 1 : 0;
            for (int mode = 0; mode < 5; mode++) result[cursor++] = (int)agents[slot].Command == mode ? 1 : 0;
            result[cursor++] = Mathf.Clamp01((float)(elapsed - agents[slot].CommandSince) / TeamTactics.MatchSeconds);
            result[cursor++] = Mathf.Clamp01(1f - (float)elapsed / TeamTactics.MatchSeconds);
            result[cursor++] = executors[slot].PathFailed ? 1 : 0;
            result[cursor++] = executors[slot].Arrived ? 1 : 0;
            if (cursor != result.Length) throw new InvalidOperationException("Tactics observation schema changed.");
        }

        private int IndexOfActor(int id)
        {
            for (int i = 0; i < 6; i++) if (bodies[i].Actor.ActorId == id) return i;
            return -1;
        }

        private void RecordShot(ShotResult shot)
        {
            if (!running || shot.EpisodeId != episode || !shotKeys.Add((shot.ShooterId, shot.Sequence))) return;
            int shooter = IndexOfActor(shot.ShooterId);
            if (shooter < 0) throw new InvalidOperationException("Shot owner belongs to another arena.");
            shotCounts[shooter]++;
            if (pairMetrics != null) foreach (var pair in pairMetrics) pair.Record(ShotSample.From(shot), settings.engagementGapSeconds);
            if (shot.Damage.Applied <= 0 || !shot.HitActorId.HasValue) return;
            hitCounts[shooter]++;
            int victim = IndexOfActor(shot.HitActorId.Value);
            if (shooter < 0 || victim < 0) throw new InvalidOperationException("A shot crossed arena ownership.");
            if (ledger.Damage(shot.EpisodeId, shooter, victim, $"shot:{shot.ShooterId}:{shot.Sequence}", shot.Damage.Applied) &&
                rallyInTransit[victim])
                rallyTransitDamage[victim / 3] += shot.Damage.Applied;
        }

        private void RecordZone(int matchId, ShotActor actor, DamageReceipt receipt)
        {
            if (!running || matchId != episode || receipt.Applied <= 0) return;
            int victim = IndexOfActor(actor.ActorId);
            if (victim < 0) throw new InvalidOperationException("Zone damaged another arena.");
            zoneDeaths[victim] |= receipt.Killed;
            ledger.Damage(matchId, -1, victim, $"zone:{tick}:{actor.ActorId}", receipt.Applied, true);
        }

        public void Interrupt()
        {
            if (!running) return;
            foreach (var group in groups) group.GroupEpisodeInterrupted();
            foreach (var agent in agents) if (agent) agent.Running = false;
            foreach (var worker in workers) if (worker) worker.Running = false;
            running = false;
        }

        private void OnDestroy()
        {
            if (disposed) return; disposed = true;
            if (zone) zone.DamageApplied -= RecordZone;
            foreach (var body in bodies) if (body && body.Weapon) body.Weapon.ShotResolved -= RecordShot;
            foreach (var group in groups) group.Dispose();
        }
    }
}
