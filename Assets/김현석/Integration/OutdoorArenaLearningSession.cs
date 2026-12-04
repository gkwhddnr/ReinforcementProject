using System;
using System.Collections;
using System.IO;
using System.Linq;
using Reinforce.Integration;
using Reinforce.Training;
using Reinforcement.Shooting;
using ReinProject.Landscape;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using UnityEngine;

namespace Reinforce.LearningIntegration
{
    [DefaultExecutionOrder(-10000), DisallowMultipleComponent]
    public sealed class OutdoorArenaLearningSession : MonoBehaviour
    {
        [SerializeField] private ArenaSpawnManager arena;
        [SerializeField] private LearningSettings settings;
        [SerializeField] private bool usePythonPolicy;
        [SerializeField] private CurriculumStage curriculumStage;
        private Unity.InferenceEngine.ModelAsset evaluationModel;
        [Header("Evaluation: assign A. Empty B uses A.")]
        [SerializeField] private Unity.InferenceEngine.ModelAsset candidateA;
        [SerializeField] private Unity.InferenceEngine.ModelAsset opponentB;
        private bool combatRewards;
        private bool search;
        private bool captureOnly;
        private const int CaptureTrainingSpawns = 8;
        [SerializeField, HideInInspector] private Vector3[] capturePositions;
        [SerializeField, HideInInspector] private Transform searchA, searchB;
        // Pairs 0–5 are introductory, 6–15 varied, 16–25 held out.
        [SerializeField, HideInInspector] private Vector3[] searchPositions;
        private int layout = -1, noEngagementRounds;
        private bool swapped;
        [Range(1, 3), Tooltip("Search training only. Set the last tier here when resuming.")]
        [SerializeField] private int startingSearchTier = 1;
        [Header("Search auxiliary objective: central flag")]
        [SerializeField] private bool useCapturePoint;
        [SerializeField] private Transform captureFlag;
        private CapturePointRound captureRound;
        private CapturePointVisual captureVisual;
        private SearchProgress progress;
        [Range(1, 4), Tooltip("Flat Capture training only. On resume, use the last captureTier from rounds.jsonl; the success window restarts.")]
        [SerializeField] private int startingCaptureTier = 1;
        private FlatCaptureProgress captureProgress;
        private int captureTier;
        private readonly Vector3[] previousPositions = new Vector3[2];
        private readonly double[] travelMeters = new double[2];
        private float minimumSeparationMeters;

        private int EvaluationRounds => curriculumStage != CurriculumStage.Legacy
            ? LearningCurriculum.EvaluationRounds(curriculumStage) : search || captureOnly ? 20 : 10;
        private int noShotRounds;
        private int successes, wins, losses, captureArrivals;
        private int damagingRounds, zoneDeathRounds;
        private string evaluationStatus;
        private bool previousBackground;
        [Tooltip("For manual Editor runs, enter the trainer --run-id to match its checkpoints.")]
        [SerializeField] private string trainingRunId;
        private enum ArchiveStage { Off, Baseline, Combat, Search, Final, Capture }
        [Tooltip("Editor only. Off uses the stage of named presentation scenes. Save before Play.")]
        [SerializeField] private ArchiveStage archiveStage;
        private readonly Pose[] starts = new Pose[2];
        private readonly double[] firstRecognitionSeconds = new double[2];
        [SerializeField] private bool automaticSimulation = true;
        [SerializeField] private bool startOfflineInEditor = true;
        private readonly CombatTelemetryBuffer shots = new CombatTelemetryBuffer();
        private readonly DuelMetrics metrics = new DuelMetrics();
        private readonly DecisionAgent[] agents = new DecisionAgent[2];
        private readonly OutdoorArenaLearningBridge[] bridges = new OutdoorArenaLearningBridge[2];
        private PlayerCombatIntegration[] combatants;
        private ArenaEnvironment environment;
        private ArenaMagneticZone zone;
        private ShotActor[] zoneActors;
        private MatchEpisodeController match;
        private bool previousAutomaticStepping, ownsAcademy, resetRequested;
        private bool usingPython, stageValidated;
        private double elapsed, nextCoverSample;
        private int tick, seed;
        private string recordsPath, runId, sessionId;
        public bool IsReady { get; private set; }
        public string Failure { get; private set; }
        public int CompletedRounds { get; private set; }
        public int EpisodeId => match ? match.EpisodeId : 0;
        public double ElapsedSeconds => elapsed;
        public bool AutomaticSimulation { get => automaticSimulation; set => automaticSimulation = value; }
        public DecisionAgent FirstAgent => agents[0];
        public DecisionAgent SecondAgent => agents[1];
        public DuelMetrics Metrics => metrics;
        public CombatTelemetryBuffer Shots => shots;
        public string RecordsPath => recordsPath;
        public CurriculumStage Stage => curriculumStage;

        public void Configure(ArenaSpawnManager source, LearningSettings configuration)
        {
            arena = source;
            settings = configuration;
        }

        private void Awake()
        {
            if (!enabled)
                return;

            combatRewards = curriculumStage == CurriculumStage.Combat ||
                (curriculumStage == CurriculumStage.Legacy && gameObject.scene.name == "OutdoorArenaLearning_Combat");
            search = LearningCurriculum.IsSearch(curriculumStage) ||
                (curriculumStage == CurriculumStage.Legacy && gameObject.scene.name == "OutdoorArenaLearning_Search");
            captureOnly = LearningCurriculum.IsCapture(curriculumStage) ||
                (curriculumStage == CurriculumStage.Legacy && gameObject.scene.name == "OutdoorArenaLearning_Capture");
#if UNITY_EDITOR
            if (UnityEditor.SessionState.GetBool("Arena.EvaluateCombat", false))
            {
                UnityEditor.SessionState.EraseBool("Arena.EvaluateCombat");
                evaluationModel = candidateA;
                if (!opponentB) opponentB = candidateA;
                if (!evaluationModel || (!captureOnly && !opponentB) || !(combatRewards || search || captureOnly))
                {
                    enabled = false;
                    throw new InvalidOperationException("Assign Candidate A in the evaluation scene.");
                }
                trainingRunId = (captureOnly ? "capture-eval-" : search ? "search-eval-" : "combat-eval-") + new string(evaluationModel.name.Select(c =>
                    char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
                previousBackground = Application.runInBackground;
                Application.runInBackground = true;
                archiveStage = captureOnly ? ArchiveStage.Capture : search ? ArchiveStage.Search : ArchiveStage.Combat;
                automaticSimulation = startOfflineInEditor = true;
                evaluationStatus = $"Evaluating A | 0/{EvaluationRounds}";
            }
#endif

            if (Application.isEditor && !startOfflineInEditor && !usePythonPolicy && !HasArgument("--arena-python"))
            {
                enabled = false;
                return;
            }

            if (!arena) arena = GetComponent<ArenaSpawnManager>();
            if (arena) arena.SetLearningControl(true);
            zone = arena ? arena.GetComponent<ArenaMagneticZone>() : null;
            if (zone) zone.LearningControlled = true;
        }

        private IEnumerator Start()
        {
            if (!PrepareArena()) yield break;
            // Newly spawned movement components must finish Start before the first Academy step.
            yield return null;
            try
            {
                bool pythonRequested = !evaluationModel && (usePythonPolicy || HasArgument("--arena-python"));
                usingPython = pythonRequested;
                if (pythonRequested && !Academy.Instance.IsCommunicatorOn)
                    throw new InvalidOperationException("Python policy requires a connected trainer. Check the trainer and SSH tunnel, then restart Play Mode.");
                previousAutomaticStepping = Academy.Instance.AutomaticSteppingEnabled;
                Academy.Instance.AutomaticSteppingEnabled = false;
                ownsAcademy = true;
                for (int i = 0; i < 2; i++)
                {
                    combatants[i].ShootingSettings.reactionDelay = settings.reactionDelay;
                    var behavior = combatants[i].gameObject.AddComponent<BehaviorParameters>();
                    behavior.BehaviorName = "DuelPPO";
                    behavior.TeamId = i;
                    behavior.BehaviorType = pythonRequested
                        ? BehaviorType.Default : BehaviorType.HeuristicOnly;
                    if (captureOnly && i == 1) behavior.BehaviorType = BehaviorType.HeuristicOnly;
                    else if (evaluationModel)
                    {
                        behavior.Model = i == 0 ? evaluationModel : opponentB;
                        behavior.BehaviorType = BehaviorType.InferenceOnly;
                    }
                    behavior.BrainParameters.VectorObservationSize = Reinforce.Decision.ObservationFrame.Size;
                    behavior.BrainParameters.NumStackedVectorObservations = 1;
                    behavior.BrainParameters.ActionSpec = ActionSpec.MakeDiscrete(5, 3, 2, 3);
                    bridges[i] = combatants[i].gameObject.AddComponent<OutdoorArenaLearningBridge>();
                    bridges[i].Configure(combatants[i], environment, settings, captureOnly);
                    agents[i] = combatants[i].gameObject.AddComponent<DecisionAgent>();
                    agents[i].AllowFire = !captureOnly;
                    agents[i].Bind(bridges[i]);
                    agents[i].DecisionPeriod = settings.decisionPeriod;
                    combatants[i].Weapon.ShotResolved += RecordShot;
                }
                match = gameObject.AddComponent<MatchEpisodeController>();
                match.Bind(agents[0], agents[1]);
                match.EpisodeFinished += FinishRound;
                match.FlushBonusTransition = Academy.Instance.EnvironmentStep;
                WriteManifest();
                Academy.Instance.EnvironmentStep();
                Academy.Instance.OnEnvironmentReset += HandleEnvironmentReset;
                BeginRound();
                IsReady = true;
                if (evaluationModel) Time.timeScale = 20;
            }
            catch (Exception e) { Fail(e); }
        }

        private bool PrepareArena()
        {
            try
            {
                if (!arena || !settings) throw new InvalidOperationException("Assign the arena and learning settings.");
                if (!zone || !zone.isActiveAndEnabled)
                    throw new InvalidOperationException("Learning scene requires an enabled ArenaMagneticZone component (use Zone Enabled to switch damage off).");
                if (FindObjectsByType<OutdoorArenaLearningSession>(FindObjectsSortMode.None).Length != 1)
                    throw new InvalidOperationException("Only one learning session may own the Academy.");
                settings.Validate();
                environment = arena.GetComponent<ArenaEnvironment>();
                if (curriculumStage == CurriculumStage.CaptureFlat)
                {
                    var flat = GetComponent<FlatCaptureArena>();
                    if (!flat || !flat.IsReady) throw new InvalidOperationException(flat ? flat.Failure : "Flat Capture setup is missing.");
                }
                if (curriculumStage != CurriculumStage.Legacy && !combatRewards && !useCapturePoint)
                    throw new InvalidOperationException("Curriculum capture/search stages require their flag objective.");
                if (curriculumStage == CurriculumStage.Search && !zone.IsCompleted)
                    throw new InvalidOperationException("Search curriculum must have a static safe zone.");
                if (curriculumStage == CurriculumStage.Zone && zone.IsCompleted)
                    throw new InvalidOperationException("Zone curriculum requires its shrinking schedule.");
                if (useCapturePoint && (!(search || captureOnly) || !captureFlag || !captureFlag.gameObject.activeInHierarchy ||
                    captureFlag.gameObject.scene != gameObject.scene || !zone.ZoneEnabled ||
                    HorizontalDistance(captureFlag.position, zone.ZoneCenter) > 0.01f))
                    throw new InvalidOperationException("Capture requires an active flag at the magnetic zone center.");
                if (captureOnly && (!useCapturePoint || !searchA || !searchB || capturePositions?.Length != 12 || !zone.IsCompleted))
                    throw new InvalidOperationException("Capture lesson requires a static zone and 8 training + 4 held-out spawns.");
                seed = int.Parse(Argument("--arena-seed", settings.runSeed.ToString()), System.Globalization.CultureInfo.InvariantCulture);
                arena.SetLearningControl(true);
                if (!arena.PrepareLearningEpisode(1, EpisodeSeed(1)))
                    throw new InvalidOperationException("The fixed arena or spawn validation failed.");
                if (useCapturePoint)
                {
                    var boundary = new GameObject("Capture Point Boundary") { layer = 2 };
                    boundary.transform.SetParent(transform, false);
                    captureVisual = boundary.AddComponent<CapturePointVisual>();
                    captureVisual.Configure(captureFlag, environment.TerrainCollider);
                }
                combatants = new[] { arena.CombatantA, arena.CombatantB };
                if (captureOnly)
                    foreach (var renderer in combatants[1].GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
                zoneActors = new ShotActor[] { combatants[0].Actor, combatants[1].Actor };
                zone.DamageApplied += RecordZoneDamage;
                return true;
            }
            catch (Exception e) { Fail(e); return false; }
        }

        private void FixedUpdate()
        {
            if (IsReady && automaticSimulation) StepSimulation();
        }

        public void StepSimulation()
        {
            if (!IsReady) return;
            try
            {
                if (!match.IsRunning) BeginRound();
                Academy.Instance.EnvironmentStep();
                // Parameters arrive with the first real decision exchange, after the empty startup step.
                if (usingPython && !stageValidated)
                {
                    float expected = Academy.Instance.EnvironmentParameters.GetWithDefault("curriculum_stage", -1f);
                    if (!LearningCurriculum.TrainerMatches(curriculumStage, expected))
                        throw new InvalidOperationException($"Trainer stage {expected} does not match Unity stage {curriculumStage}. Use the matching curriculum config and scene.");
                    stageValidated = true;
                }
                if (resetRequested)
                {
                    resetRequested = false;
                    return;
                }
                if (!agents[0].IsRunning || !agents[1].IsRunning)
                    throw new InvalidOperationException("A participant lost its ready learning connection.");
                bridges[0].StepMovement();
                if (!captureOnly) bridges[1].StepMovement();
                Physics.SyncTransforms();
                double time = elapsed + Time.fixedDeltaTime;
                if (captureOnly)
                {
                    StepCaptureLesson(time);
                    return;
                }
                // Alternate tie priority instead of giving the same actor every first hitscan.
                int first = EpisodeId % 2;
                combatants[first].StepLearningCombat(EpisodeId, tick, time);
                combatants[1 - first].StepLearningCombat(EpisodeId, tick, time);
                if (curriculumStage != CurriculumStage.Search)
                    zone.StepSimulation(Time.fixedDeltaTime, EpisodeId, time, zoneActors);
                for (int i = 0; i < 2; i++)
                    if (metrics.Players[i].aliveAtEnd && zone.IsOutside(combatants[i].transform.position))
                        metrics.Players[i].outsideZoneSeconds += Time.fixedDeltaTime;
                elapsed = time;
                if (captureRound != null)
                {
                    var reward = captureRound.Step(HorizontalDistance(combatants[0].transform.position, captureFlag.position),
                        HorizontalDistance(combatants[1].transform.position, captureFlag.position),
                        combatants[0].Actor.Alive, combatants[1].Actor.Alive, Time.fixedDeltaTime, (float)time, settings.enableBonuses,
                        combatants[0].HasTarget, combatants[1].HasTarget);
                    agents[0].AddReward(reward.First);
                    agents[1].AddReward(reward.Second);
                }
                if (search)
                {
                    for (int i = 0; i < 2; i++)
                    {
                        Vector3 position = combatants[i].transform.position;
                        travelMeters[i] += HorizontalDistance(position, previousPositions[i]);
                        previousPositions[i] = position;
                    }
                    minimumSeparationMeters = Mathf.Min(minimumSeparationMeters,
                        HorizontalDistance(previousPositions[0], previousPositions[1]));
                }
                for (int i = 0; i < 2; i++)
                {
                    if (firstRecognitionSeconds[i] < 0 && combatants[i].HasTarget)
                        firstRecognitionSeconds[i] = time;
                    var player = metrics.Players[i];
                    player.ObserveInput(combatants[i].HasTarget, bridges[i].LastAction.Fire, Time.fixedDeltaTime);
                    if (search && settings.enableBonuses && combatants[i].HasTarget && player.recognitionReward == 0)
                    {
                        player.recognitionReward = 0.05f;
                        agents[i].AddReward(player.recognitionReward);
                    }
                    if ((combatRewards || search) && settings.enableBonuses && player.damageDealt > 0 && player.firstDamageReward == 0)
                    {
                        player.firstDamageReward = 0.20f;
                        agents[i].AddReward(player.firstDamageReward);
                    }
                }
                tick++;
                bool a = combatants[0].Actor.Alive, b = combatants[1].Actor.Alive;
                metrics.ObserveLife((float)elapsed, a, b);
                if (elapsed + 0.00001d >= nextCoverSample)
                {
                    metrics.SampleCover(0, elapsed, IsCovered(0), settings);
                    metrics.SampleCover(1, elapsed, IsCovered(1), settings);
                    nextCoverSample = elapsed + settings.coverSampleSeconds;
                }
                if (!a) match.ReportDefeat(EpisodeId, 0);
                if (!b) match.ReportDefeat(EpisodeId, 1);
                if (!a || !b || elapsed + 0.00001d >= DuelEpisode.TimeLimitSeconds)
                    for (int i = 0; i < 2; i++)
                        match.QueueTerminalBonus(EpisodeId, i, "round-bonus", metrics.CalculateBonus(i,
                            combatants[i].Actor.MaxHealth, combatants[1 - i].Actor.MaxHealth, settings, combatRewards, search));
                match.CompleteSimulationStep(Time.fixedDeltaTime);
            }
            catch (Exception e) { Fail(e); }
        }

        private void BeginRound()
        {
            int id = match.EpisodeId + 1;
            if (search) SetSearchLayout();
            if (captureOnly) SetCaptureLayout();
            if (!arena.PrepareLearningEpisode(id, EpisodeSeed(id)))
                throw new InvalidOperationException("Fixed respawn failed; no new round was started.");
            if (captureOnly)
                foreach (var combatant in combatants) combatant.SetOpponents(Array.Empty<ShotActor>());
            elapsed = nextCoverSample = 0d;
            for (int i = 0; i < 2; i++)
            {
                var body = combatants[i].transform;
                starts[i] = new Pose(body.position, body.rotation);
                previousPositions[i] = body.position;
                travelMeters[i] = 0;
                firstRecognitionSeconds[i] = -1;
            }
            tick = 0;
            minimumSeparationMeters = HorizontalDistance(previousPositions[0], previousPositions[1]);
            shots.BeginEpisode(id);
            metrics.Begin(id, combatants[0].Actor.ActorId, combatants[1].Actor.ActorId);
            captureRound = useCapturePoint ? new CapturePointRound(
                HorizontalDistance(previousPositions[0], captureFlag.position),
                HorizontalDistance(previousPositions[1], captureFlag.position),
                curriculumStage == CurriculumStage.CaptureFlat, curriculumStage == CurriculumStage.Search) : null;
            if (captureRound != null)
                for (int i = 0; i < 2; i++) metrics.Players[i].capture = captureRound.Players[i];
            if (!match.StartMatch()) throw new InvalidOperationException("Learning participants could not start.");
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
            => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        private void StepCaptureLesson(double time)
        {
            elapsed = time;
            Vector3 position = combatants[0].transform.position;
            travelMeters[0] += HorizontalDistance(position, previousPositions[0]);
            previousPositions[0] = position;
            var reward = captureRound.Step(HorizontalDistance(position, captureFlag.position),
                HorizontalDistance(combatants[1].transform.position, captureFlag.position),
                combatants[0].Actor.Alive, false, Time.fixedDeltaTime, (float)time, settings.enableBonuses);
            agents[0].AddReward(reward.First);
            metrics.ObserveLife((float)elapsed, combatants[0].Actor.Alive, combatants[1].Actor.Alive);
            // The idle B is only a local match placeholder; only A is sent to Python.
            var outcome = CapturePointRound.NavigationOutcome(combatants[0].Actor.Alive,
                captureRound.Players[0].firstEntrySeconds >= 0f, elapsed);
            if (outcome == DuelOutcome.FirstWins) match.ReportDefeat(EpisodeId, 1);
            else if (outcome == DuelOutcome.SecondWins) match.ReportDefeat(EpisodeId, 0);
            match.CompleteSimulationStep(Time.fixedDeltaTime);
        }

        private void SetCaptureLayout()
        {
            int count = evaluationModel ? 4 : CaptureTrainingSpawns;
            layout = (evaluationModel ? CaptureTrainingSpawns : 0) + CompletedRounds % count;
            float yaw = evaluationModel ? CompletedRounds / count * 72f : CompletedRounds / count % 4 * 90f;
            Vector3 position = capturePositions[layout];
            captureTier = 0;
            if (curriculumStage == CurriculumStage.CaptureFlat)
            {
                captureTier = 4;
                if (!evaluationModel)
                {
                    captureProgress ??= new FlatCaptureProgress(startingCaptureTier);
                    captureTier = captureProgress.Tier;
                    position = captureFlag.position + Vector3.ProjectOnPlane(position - captureFlag.position, Vector3.up).normalized * captureProgress.SpawnRadius;
                    yaw = captureProgress.YawOffset;
                }
            }
            Vector3 towardFlag = Vector3.ProjectOnPlane(captureFlag.position - position, Vector3.up);
            if (towardFlag.magnitude <= CapturePointRound.Radius)
                throw new InvalidOperationException("Capture lesson must start outside the goal radius.");
            searchA.SetPositionAndRotation(position, Quaternion.AngleAxis(yaw, Vector3.up) * Quaternion.LookRotation(towardFlag));
            var movement = combatants[0].Movement.Settings;
            if (!environment.TryPrepare(movement.standingHeight, movement.colliderRadius, out string failure))
                throw new InvalidOperationException(failure);
        }

        private void SetSearchLayout()
        {
            if (!searchA || !searchB || searchPositions?.Length != 52)
                throw new InvalidOperationException("Search requires 26 validated spawn pairs.");
            int round = CompletedRounds;
            if (evaluationModel)
            {
                layout = 16 + round / 2;
                swapped = round % 2 == 1;
            }
            else
            {
                progress ??= new SearchProgress(Mathf.Clamp(startingSearchTier, 1, 3), useCapturePoint, curriculumStage == CurriculumStage.Search);
                if (progress.CanAdvance)
                {
                    progress = new SearchProgress(progress.Tier + 1, useCapturePoint, curriculumStage == CurriculumStage.Search);
                    Debug.Log($"Search advanced to tier {progress.Tier}");
                }
                layout = progress.SelectLayout(seed, out swapped);
            }
            Vector3 a = searchPositions[2 * layout + (swapped ? 1 : 0)];
            Vector3 b = searchPositions[2 * layout + (swapped ? 0 : 1)];
            Vector3 forward = Vector3.ProjectOnPlane(b - a, Vector3.up);
            searchA.SetPositionAndRotation(a, Quaternion.LookRotation(forward));
            searchB.SetPositionAndRotation(b, Quaternion.LookRotation(-forward));
            var movement = combatants[0].Movement.Settings;
            if (!environment.TryPrepare(movement.standingHeight, movement.colliderRadius, out string failure))
                throw new InvalidOperationException(failure);
        }

        private int EpisodeSeed(int id) => unchecked(seed + (search && evaluationModel ? 1000 + layout : id) * 7919);

        private void HandleEnvironmentReset()
        {
            resetRequested = true;
            if (match && match.IsRunning) match.AbortMatch();
        }

        private void RecordShot(ShotResult shot)
        {
            if (shots.TryRecord(shot)) metrics.Record(ShotSample.From(shot), settings.engagementGapSeconds);
        }

        private void RecordZoneDamage(int episodeId, ShotActor actor, DamageReceipt receipt)
        {
            if (!match || !match.IsRunning || episodeId != EpisodeId) return;
            for (int i = 0; i < 2; i++)
            {
                if (actor != zoneActors[i]) continue;
                var player = metrics.Players[i];
                player.zoneDamageReceived += receipt.Applied;
                player.killedByZone |= receipt.Killed;
                // Keep environmental damage separate from combat metrics; penalize it immediately, once.
                float penalty = settings.enableBonuses ? settings.damageReceivedWeight * receipt.Applied / combatants[i].Actor.MaxHealth : 0f;
                player.zonePenalty += penalty;
                agents[i].AddReward(penalty);
            }
        }

        private bool IsCovered(int player)
        {
            if (!combatants[player].Actor.Alive || !combatants[1 - player].Actor.Alive) return false;
            var query = combatants[1 - player].Weapon.QueryShotLine(combatants[player].Actor.AimPoint, elapsed);
            return query.Valid && !query.OutOfRange && query.Contact.Kind == ContactKind.Obstacle &&
                environment.TryGetCover(query.Contact.Collider, out _);
        }

        private void FinishRound(EpisodeResult result)
        {
            if (result.Outcome != DuelOutcome.Aborted) CompletedRounds++;
            if (progress != null && result.Outcome != DuelOutcome.Aborted)
                progress.Record(firstRecognitionSeconds[0] >= 0, metrics.Players[0].shots > 0,
                    metrics.Players[0].capture != null && (curriculumStage == CurriculumStage.Search
                        ? metrics.Players[0].capture.ReachedFromOutside : metrics.Players[0].capture.firstEntrySeconds >= 0),
                    metrics.Players[0].damageDealt > 0f);
            var record = new RoundRecord
            {
                runId = runId, sessionId = sessionId, episodeId = result.EpisodeId,
                episodeSeed = EpisodeSeed(result.EpisodeId), starts = starts,
                searchLayout = layout, swapped = swapped,
                captureEnabled = useCapturePoint,
                captureOnly = captureOnly,
                searchCenterProgress = curriculumStage == CurriculumStage.Search,
                captureSuccess = captureOnly && result.Outcome == DuelOutcome.FirstWins,
                captureTier = captureTier,
                searchTier = progress?.Tier ?? 0,
                windowRounds = progress?.WindowRounds ?? 0,
                recognizedRounds = progress?.Found ?? 0, firedRounds = progress?.Fired ?? 0,
                capturedRounds = progress?.Captured ?? 0,
                damagingWindowRounds = progress?.Damaging ?? 0,
                travelMeters = search || captureOnly ? travelMeters : null,
                minimumSeparationMeters = search ? minimumSeparationMeters : -1,
                firstRecognitionSeconds = firstRecognitionSeconds,
                schema = LearningSettings.Schema, outcome = result.Outcome.ToString(),
                seconds = result.ElapsedSeconds,
                firstReward = result.FirstReward + metrics.Players[0].firstDamageReward + metrics.Players[0].recognitionReward + metrics.Players[0].zonePenalty + (metrics.Players[0].capture?.reward ?? 0f),
                secondReward = captureOnly ? 0f : result.SecondReward + metrics.Players[1].firstDamageReward + metrics.Players[1].recognitionReward + metrics.Players[1].zonePenalty + (metrics.Players[1].capture?.reward ?? 0f),
                players = captureOnly ? new[] { metrics.Players[0] } : metrics.Players, shots = shots.Shots.ToArray()
            };
            File.AppendAllText(recordsPath, JsonUtility.ToJson(record) + "\n");
            if (captureProgress != null && result.Outcome != DuelOutcome.Aborted &&
                captureProgress.Record(result.Outcome == DuelOutcome.FirstWins))
                Debug.Log($"Flat Capture advanced to tier {captureProgress.Tier}: {captureProgress.SpawnRadius:0.#}m, yaw {captureProgress.YawOffset:0.#} degrees.");
            if (!evaluationModel || result.Outcome == DuelOutcome.Aborted) return;
            var player = metrics.Players[0];
            if (player.damageDealt > 0f) damagingRounds++;
            if (player.killedByZone) zoneDeathRounds++;
            if (player.capture != null && (curriculumStage == CurriculumStage.Search
                ? player.capture.ReachedFromOutside : player.capture.firstEntrySeconds >= 0f)) captureArrivals++;
            if (player.shots == 0) noShotRounds++;
            if (player.engagements == 0) noEngagementRounds++;
            if (player.shots > 0 && (search ? firstRecognitionSeconds[0] > Time.fixedDeltaTime : player.damageDealt > 0)) successes++;
            if (result.Outcome == DuelOutcome.FirstWins) wins++;
            if (result.Outcome == DuelOutcome.SecondWins) losses++;
            evaluationStatus = $"A | {CompletedRounds}/10 | Shot + damage {successes} | No shot {noShotRounds} | W {wins} L {losses} D {CompletedRounds - wins - losses}";
            if (search)
                evaluationStatus = $"A | {CompletedRounds}/20 | Found + fired {successes} | No engagement {noEngagementRounds} | W {wins} L {losses} D {CompletedRounds - wins - losses}";
            if (useCapturePoint) evaluationStatus += $" | Flag {captureArrivals}/{CompletedRounds}";
            if (captureOnly) evaluationStatus = $"Capture | {CompletedRounds}/20 | Reached {wins} | Failed {losses}";
            if (curriculumStage != CurriculumStage.Legacy)
                evaluationStatus = $"{curriculumStage} | {CompletedRounds}/{EvaluationRounds} | Damage {damagingRounds} | Flag {captureArrivals} | Zone deaths {zoneDeathRounds}";
            if (CompletedRounds == EvaluationRounds)
            {
                IsReady = false;
                Time.timeScale = 1;
                bool passed = curriculumStage != CurriculumStage.Legacy
                    ? LearningCurriculum.Passes(curriculumStage, CompletedRounds, damagingRounds, captureArrivals, zoneDeathRounds)
                    : captureOnly ? wins >= 16 : successes >= 8;
                evaluationStatus += curriculumStage == CurriculumStage.Legacy && search ? " | Compare with baseline" : passed ? " | PASS" : " | FAIL";
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(recordsPath), "evaluation.txt"), evaluationStatus);
                Debug.Log(evaluationStatus + "\n" + recordsPath);
            }
        }

        private void OnGUI()
        {
            if (curriculumStage != CurriculumStage.Legacy)
                GUI.Label(new Rect(10, 65, 440, 25), $"Curriculum {(int)curriculumStage}/5: {curriculumStage}");
            if (captureProgress != null)
                GUI.Label(new Rect(10, 90, 750, 25), $"Flat Capture tier {captureProgress.Tier}/4 | Last {captureProgress.WindowRounds}/20: {captureProgress.Successes} reached | " +
                    (captureProgress.Tier < 4 ? "16/20 to advance" : "Final tier; run held-out evaluation after training"));
            if (curriculumStage == CurriculumStage.Search && progress != null)
                GUI.Label(new Rect(10, 90, 1000, 25), $"Search tier {progress.Tier}/3 | Rounds {progress.Rounds}/40 min | Last {progress.WindowRounds}/20: damage {progress.Damaging}, reached {progress.Captured} | " +
                    (progress.Tier < 3 ? "14 each to advance" : "Final tier; evaluate after training"));
            if (useCapturePoint && captureFlag)
            {
                string label = $"Yellow capture boundary: radius {CapturePointRound.Radius:0.#} m / diameter {2f * CapturePointRound.Radius:0.#} m";
                if (combatants != null && combatants[0])
                {
                    float distance = HorizontalDistance(combatants[0].transform.position, captureFlag.position);
                    label += $"\nA distance to flag: {distance:0.0} m | {(distance <= CapturePointRound.Radius ? "Inside" : "Outside")}";
                }
                GUI.Box(new Rect(10, 10, 440, 50), label);
            }
            if (!evaluationModel) return;
            GUILayout.BeginArea(new Rect(10, Screen.height - 110, Screen.width - 20, 105), GUI.skin.box);
            GUILayout.Label(captureOnly ? $"Capture {evaluationModel.name}" : $"A {evaluationModel.name}   B {opponentB.name}");
            GUILayout.Label(string.IsNullOrEmpty(Failure) ? evaluationStatus : Failure);
            if (IsReady && GUILayout.Button(Time.timeScale > 1 ? "Watch at 1x" : "Evaluate at 20x", GUILayout.Width(150)))
                Time.timeScale = Time.timeScale > 1 ? 1 : 20;
#if UNITY_EDITOR
            if (CompletedRounds == EvaluationRounds && GUILayout.Button("Open results", GUILayout.Width(150)))
                UnityEditor.EditorUtility.RevealInFinder(recordsPath);
#endif
            GUILayout.EndArea();
        }

        private void WriteManifest()
        {
            if (Application.isEditor && archiveStage == ArchiveStage.Off && curriculumStage != CurriculumStage.Legacy)
                archiveStage = captureOnly ? ArchiveStage.Capture : search ? ArchiveStage.Search : ArchiveStage.Combat;
            if (Application.isEditor && archiveStage == ArchiveStage.Off)
                archiveStage = gameObject.scene.name switch
                {
                    "OutdoorArenaLearning_Combat" => ArchiveStage.Combat,
                    "OutdoorArenaLearning_Search" => ArchiveStage.Search,
                    "OutdoorArenaLearning_Final" => ArchiveStage.Final,
                    "OutdoorArenaLearning_Capture" => ArchiveStage.Capture,
                    _ => ArchiveStage.Off
                };
            runId = Argument("--arena-run-id", string.IsNullOrEmpty(trainingRunId)
                ? "review-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") : trainingRunId);
            if (string.IsNullOrWhiteSpace(runId) || runId == "." || runId == ".." || runId.Any(c => !char.IsLetterOrDigit(c) && c != '-' && c != '_' && c != '.'))
                throw new ArgumentException("Run ID may contain only letters, digits, dots, hyphens and underscores.");
            sessionId = Guid.NewGuid().ToString("N");
            string root = Application.isEditor
                ? Path.Combine(Application.dataPath, "김현석", "PresentationArchives")
                : Path.Combine(Application.persistentDataPath, "LearningRuns");
            if (archiveStage != ArchiveStage.Off && !Application.isEditor)
                throw new InvalidOperationException("Presentation archives require the Editor.");
            if (Application.isEditor && archiveStage == ArchiveStage.Off)
                root = Path.Combine(root, "LearningRuns");
            root = Argument("--arena-results", root);
            if (archiveStage != ArchiveStage.Off)
                root = Path.Combine(root, $"{(int)archiveStage:00}_{archiveStage.ToString().ToLowerInvariant()}");
            string directory = Path.Combine(root, runId, sessionId);
            Directory.CreateDirectory(directory);
            if (archiveStage != ArchiveStage.Off) SaveEnvironment(directory);
            recordsPath = Path.Combine(directory, "rounds.jsonl");
            File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonUtility.ToJson(new RunManifest
            {
                runId = runId, sessionId = sessionId, schema = LearningSettings.Schema, seed = seed,
                curriculumStage = curriculumStage.ToString(),
                stage = archiveStage.ToString(), scene = gameObject.scene.path,
                evaluationModel = evaluationModel ? evaluationModel.name : null,
                rewardMode = curriculumStage == CurriculumStage.Search ? SearchProgress.RewardVersion : curriculumStage == CurriculumStage.CaptureFlat ? FlatCaptureProgress.RewardVersion : captureOnly ? "capture-navigation-v1" : useCapturePoint ? "search-flag-capture-v1" : search ? "search-recognition-damage" : combatRewards ? "combat-first-damage" : "standard",
                capturePointJson = useCapturePoint ? JsonUtility.ToJson(new CaptureManifest
                {
                    center = captureFlag.position, radius = CapturePointRound.Radius,
                    approachLimit = curriculumStage == CurriculumStage.CaptureFlat || curriculumStage == CurriculumStage.Search
                        ? CapturePointRound.NavigationApproachLimit : CapturePointRound.ApproachLimit,
                    timeCostPerSecond = curriculumStage == CurriculumStage.CaptureFlat || curriculumStage == CurriculumStage.Search
                        ? CapturePointRound.NavigationTimeCostPerSecond : 0f,
                    pauseApproachWhenTargetVisible = curriculumStage == CurriculumStage.Search,
                    trainingWindowRounds = curriculumStage == CurriculumStage.Search ? SearchProgress.WindowSize : 0,
                    minimumTrainingRounds = curriculumStage == CurriculumStage.Search ? SearchProgress.MinimumRounds : 0,
                    requiredDamageRounds = curriculumStage == CurriculumStage.Search ? SearchProgress.RequiredDamageRounds : 0,
                    requiredArrivalRounds = curriculumStage == CurriculumStage.Search ? SearchProgress.RequiredArrivalRounds : 0,
                    startingTier = evaluationModel ? 0 : curriculumStage == CurriculumStage.CaptureFlat ? startingCaptureTier : curriculumStage == CurriculumStage.Search ? startingSearchTier : 0,
                    entryReward = CapturePointRound.EntryReward,
                    holdLimit = CapturePointRound.HoldLimit, holdPerSecond = CapturePointRound.HoldPerSecond,
                    timeLimitSeconds = captureOnly ? CapturePointRound.NavigationTimeLimit : DuelEpisode.TimeLimitSeconds,
                    successOnEntry = captureOnly
                }) : null,
#if UNITY_EDITOR
                modelA = evaluationModel ? UnityEditor.AssetDatabase.GetAssetPath(evaluationModel) : null,
                modelB = evaluationModel && !captureOnly ? UnityEditor.AssetDatabase.GetAssetPath(opponentB) : null,
#endif
                unity = Application.unityVersion, mapId = environment.MapId, mapVersion = environment.MapVersion,
                spawnLayoutId = environment.SpawnLayoutId, settingsJson = JsonUtility.ToJson(settings),
                movementJson = JsonUtility.ToJson(combatants[0].Movement.Settings),
                shootingJson = JsonUtility.ToJson(combatants[0].ShootingSettings),
                zoneJson = JsonUtility.ToJson(zone),
                codeRevision = Argument("--arena-code-revision", "unspecified")
            }, true));
        }

        private void Fail(Exception exception)
        {
            Failure = exception.Message;
            IsReady = false;
            if (match && match.IsRunning) match.AbortMatch();
            foreach (var bridge in bridges) if (bridge) bridge.ApplyAction(default);
            Debug.LogException(exception, this);
        }

        private void OnDisable()
        {
            if (captureVisual) Destroy(captureVisual.gameObject);
            if (evaluationModel)
            {
                Time.timeScale = 1;
                Application.runInBackground = previousBackground;
            }
            IsReady = false;
            if (zone) zone.DamageApplied -= RecordZoneDamage;
            if (match)
            {
                match.AbortMatch();
                match.EpisodeFinished -= FinishRound;
                match.FlushBonusTransition = null;
            }
            if (combatants != null)
                foreach (var combatant in combatants)
                    if (combatant && combatant.Weapon) combatant.Weapon.ShotResolved -= RecordShot;
            if (ownsAcademy && Academy.IsInitialized)
            {
                Academy.Instance.OnEnvironmentReset -= HandleEnvironmentReset;
                Academy.Instance.AutomaticSteppingEnabled = previousAutomaticStepping;
            }
        }

        private void OnDrawGizmos()
        {
            if (!useCapturePoint || !captureFlag || Application.isPlaying) return;
            var map = GetComponent<ArenaEnvironment>();
            CapturePointVisual.DrawGizmo(captureFlag, map ? map.TerrainCollider : null);
        }

        private static bool HasArgument(string key) => Environment.GetCommandLineArgs().Contains(key);
        private static string Argument(string key, string fallback) => Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith(key + "=", StringComparison.Ordinal))?.Substring(key.Length + 1) ?? fallback;

        [Serializable] private sealed class RunManifest
        {
            public string runId, sessionId, schema, unity, mapId, spawnLayoutId, settingsJson, movementJson, shootingJson, zoneJson, capturePointJson, codeRevision;
            public int seed, mapVersion;
            public string stage, scene, evaluationModel, modelA, modelB, rewardMode, curriculumStage;
        }
        [Serializable] private sealed class CaptureManifest
        {
            public Vector3 center;
            public float radius, approachLimit, entryReward, holdLimit, holdPerSecond;
            public float timeCostPerSecond;
            public int startingTier;
            public float timeLimitSeconds;
            public bool successOnEntry;
            public bool pauseApproachWhenTargetVisible;
            public int trainingWindowRounds, minimumTrainingRounds, requiredDamageRounds, requiredArrivalRounds;
        }
        private static void SaveEnvironment(string directory)
        {
            string path = Path.Combine(directory, "environment.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(path + ".partial", System.IO.Compression.ZipArchiveMode.Create))
            {
                foreach (string folder in new[] { "Assets", "Packages", "ProjectSettings" })
                foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    string entry = file.Replace('\\', '/');
                    if (entry.StartsWith("Assets/김현석/PresentationArchives/", StringComparison.OrdinalIgnoreCase) ||
                        entry == "Assets/김현석/PresentationArchives.meta" ||
                        entry.Contains("/.venv/") || entry.Contains("/__pycache__/") ||
                        entry.EndsWith("/environment.zip") || entry.EndsWith("/environment.zip.partial")) continue;
                    System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, file, entry);
                }
            }
            File.Move(path + ".partial", path);
        }

        [Serializable] private sealed class RoundRecord
        {
            public string runId, sessionId, schema, outcome;
            public int episodeId;
            public int episodeSeed;
            public int searchLayout;
            public int searchTier, windowRounds, recognizedRounds, firedRounds, capturedRounds;
            public int damagingWindowRounds;
            public int captureTier;
            public double[] travelMeters;
            public float minimumSeparationMeters;
            public bool swapped;
            public bool captureEnabled;
            public bool captureOnly, captureSuccess;
            public bool searchCenterProgress;
            public Pose[] starts;
            public double[] firstRecognitionSeconds;
            public float seconds, firstReward, secondReward;
            public PlayerRoundMetrics[] players;
            public ShotSample[] shots;
        }
    }
}
