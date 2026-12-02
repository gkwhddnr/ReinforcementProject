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
        private Unity.InferenceEngine.ModelAsset evaluationModel;
        [Header("Combat evaluation menu only (empty = DuelPPO-100401)")]
        [SerializeField] private Unity.InferenceEngine.ModelAsset candidateA;
        [SerializeField] private Unity.InferenceEngine.ModelAsset opponentB;
        private bool combatRewards;
        private int noShotRounds;
        private int successes, wins, losses;
        private string evaluationStatus;
        private bool previousBackground;
        [Tooltip("For manual Editor runs, enter the trainer --run-id to match its checkpoints.")]
        [SerializeField] private string trainingRunId;
        private enum ArchiveStage { Off, Baseline, Combat, Search, Final }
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
        private MatchEpisodeController match;
        private bool previousAutomaticStepping, ownsAcademy, resetRequested;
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

        public void Configure(ArenaSpawnManager source, LearningSettings configuration)
        {
            arena = source;
            settings = configuration;
        }

        private void Awake()
        {
            if (!enabled)
                return;

            combatRewards = gameObject.scene.name == "OutdoorArenaLearning_Combat";
#if UNITY_EDITOR
            if (UnityEditor.SessionState.GetBool("Arena.EvaluateCombat", false))
            {
                UnityEditor.SessionState.EraseBool("Arena.EvaluateCombat");
                var baseline = UnityEditor.AssetDatabase.LoadAssetAtPath<Unity.InferenceEngine.ModelAsset>(
                    "Assets/김현석/Training/Data/DuelPPO-100401.onnx");
                evaluationModel = candidateA ? candidateA : baseline;
                if (!opponentB) opponentB = baseline;
                if (!evaluationModel || !opponentB || !combatRewards)
                {
                    enabled = false;
                    throw new InvalidOperationException("Combat evaluation requires the Combat scene and DuelPPO-100401.onnx.");
                }
                trainingRunId = "combat-eval-" + new string(evaluationModel.name.Select(c =>
                    char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
                previousBackground = Application.runInBackground;
                Application.runInBackground = true;
                archiveStage = ArchiveStage.Combat;
                automaticSimulation = startOfflineInEditor = true;
                evaluationStatus = "Evaluating A | 0/10";
            }
#endif

            if (Application.isEditor && !startOfflineInEditor && !usePythonPolicy && !HasArgument("--arena-python"))
            {
                enabled = false;
                return;
            }

            if (!arena) arena = GetComponent<ArenaSpawnManager>();
            if (arena) arena.SetLearningControl(true);
        }

        private IEnumerator Start()
        {
            if (!PrepareArena()) yield break;
            // Newly spawned movement components must finish Start before the first Academy step.
            yield return null;
            try
            {
                bool pythonRequested = !evaluationModel && (usePythonPolicy || HasArgument("--arena-python"));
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
                    if (evaluationModel)
                    {
                        behavior.Model = i == 0 ? evaluationModel : opponentB;
                        behavior.BehaviorType = BehaviorType.InferenceOnly;
                    }
                    behavior.BrainParameters.VectorObservationSize = Reinforce.Decision.ObservationFrame.Size;
                    behavior.BrainParameters.NumStackedVectorObservations = 1;
                    behavior.BrainParameters.ActionSpec = ActionSpec.MakeDiscrete(5, 3, 2, 3);
                    bridges[i] = combatants[i].gameObject.AddComponent<OutdoorArenaLearningBridge>();
                    bridges[i].Configure(combatants[i], environment, settings);
                    agents[i] = combatants[i].gameObject.AddComponent<DecisionAgent>();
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
                if (FindObjectsByType<OutdoorArenaLearningSession>(FindObjectsSortMode.None).Length != 1)
                    throw new InvalidOperationException("Only one learning session may own the Academy.");
                settings.Validate();
                environment = arena.GetComponent<ArenaEnvironment>();
                seed = int.Parse(Argument("--arena-seed", settings.runSeed.ToString()), System.Globalization.CultureInfo.InvariantCulture);
                arena.SetLearningControl(true);
                if (!arena.PrepareLearningEpisode(1, EpisodeSeed(1)))
                    throw new InvalidOperationException("The fixed arena or spawn validation failed.");
                combatants = new[] { arena.CombatantA, arena.CombatantB };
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
                if (resetRequested)
                {
                    resetRequested = false;
                    return;
                }
                if (!agents[0].IsRunning || !agents[1].IsRunning)
                    throw new InvalidOperationException("A participant lost its ready learning connection.");
                bridges[0].StepMovement();
                bridges[1].StepMovement();
                Physics.SyncTransforms();
                double time = elapsed + Time.fixedDeltaTime;
                // Alternate tie priority instead of giving the same actor every first hitscan.
                int first = EpisodeId % 2;
                combatants[first].StepLearningCombat(EpisodeId, tick, time);
                combatants[1 - first].StepLearningCombat(EpisodeId, tick, time);
                elapsed = time;
                for (int i = 0; i < 2; i++)
                {
                    if (firstRecognitionSeconds[i] < 0 && combatants[i].HasTarget)
                        firstRecognitionSeconds[i] = time;
                    var player = metrics.Players[i];
                    player.ObserveInput(combatants[i].HasTarget, bridges[i].LastAction.Fire, Time.fixedDeltaTime);
                    if (combatRewards && settings.enableBonuses && player.damageDealt > 0 && player.firstDamageReward == 0)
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
                            combatants[i].Actor.MaxHealth, combatants[1 - i].Actor.MaxHealth, settings, combatRewards));
                match.CompleteSimulationStep(Time.fixedDeltaTime);
            }
            catch (Exception e) { Fail(e); }
        }

        private void BeginRound()
        {
            int id = match.EpisodeId + 1;
            if (!arena.PrepareLearningEpisode(id, EpisodeSeed(id)))
                throw new InvalidOperationException("Fixed respawn failed; no new round was started.");
            elapsed = nextCoverSample = 0d;
            for (int i = 0; i < 2; i++)
            {
                var body = combatants[i].transform;
                starts[i] = new Pose(body.position, body.rotation);
                firstRecognitionSeconds[i] = -1;
            }
            tick = 0;
            shots.BeginEpisode(id);
            metrics.Begin(id, combatants[0].Actor.ActorId, combatants[1].Actor.ActorId);
            if (!match.StartMatch()) throw new InvalidOperationException("Learning participants could not start.");
        }

        private int EpisodeSeed(int id) => unchecked(seed + id * 7919);

        private void HandleEnvironmentReset()
        {
            resetRequested = true;
            if (match && match.IsRunning) match.AbortMatch();
        }

        private void RecordShot(ShotResult shot)
        {
            if (shots.TryRecord(shot)) metrics.Record(ShotSample.From(shot), settings.engagementGapSeconds);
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
            var record = new RoundRecord
            {
                runId = runId, sessionId = sessionId, episodeId = result.EpisodeId,
                episodeSeed = EpisodeSeed(result.EpisodeId), starts = starts,
                firstRecognitionSeconds = firstRecognitionSeconds,
                schema = LearningSettings.Schema, outcome = result.Outcome.ToString(),
                seconds = result.ElapsedSeconds,
                firstReward = result.FirstReward + metrics.Players[0].firstDamageReward,
                secondReward = result.SecondReward + metrics.Players[1].firstDamageReward,
                players = metrics.Players, shots = shots.Shots.ToArray()
            };
            File.AppendAllText(recordsPath, JsonUtility.ToJson(record) + "\n");
            if (!evaluationModel || result.Outcome == DuelOutcome.Aborted) return;
            var player = metrics.Players[0];
            if (player.shots == 0) noShotRounds++;
            if (player.shots > 0 && player.damageDealt > 0) successes++;
            if (result.Outcome == DuelOutcome.FirstWins) wins++;
            if (result.Outcome == DuelOutcome.SecondWins) losses++;
            evaluationStatus = $"A | {CompletedRounds}/10 | Shot + damage {successes} | No shot {noShotRounds} | W {wins} L {losses} D {CompletedRounds - wins - losses}";
            if (CompletedRounds == 10)
            {
                IsReady = false;
                Time.timeScale = 1;
                evaluationStatus += successes >= 8 ? " | PASS" : " | FAIL";
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(recordsPath), "evaluation.txt"), evaluationStatus);
                Debug.Log(evaluationStatus + "\n" + recordsPath);
            }
        }

        private void OnGUI()
        {
            if (!evaluationModel) return;
            GUILayout.BeginArea(new Rect(10, Screen.height - 110, Screen.width - 20, 105), GUI.skin.box);
            GUILayout.Label($"A {evaluationModel.name}   B {opponentB.name}");
            GUILayout.Label(string.IsNullOrEmpty(Failure) ? evaluationStatus : Failure);
            if (IsReady && GUILayout.Button(Time.timeScale > 1 ? "Watch at 1x" : "Evaluate at 20x", GUILayout.Width(150)))
                Time.timeScale = Time.timeScale > 1 ? 1 : 20;
#if UNITY_EDITOR
            if (CompletedRounds == 10 && GUILayout.Button("Open results", GUILayout.Width(150)))
                UnityEditor.EditorUtility.RevealInFinder(recordsPath);
#endif
            GUILayout.EndArea();
        }

        private void WriteManifest()
        {
            if (Application.isEditor && archiveStage == ArchiveStage.Off)
                archiveStage = gameObject.scene.name switch
                {
                    "OutdoorArenaLearning_Combat" => ArchiveStage.Combat,
                    "OutdoorArenaLearning_Search" => ArchiveStage.Search,
                    "OutdoorArenaLearning_Final" => ArchiveStage.Final,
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
                stage = archiveStage.ToString(), scene = gameObject.scene.path,
                evaluationModel = evaluationModel ? evaluationModel.name : null,
                rewardMode = combatRewards ? "combat-first-damage" : "standard",
#if UNITY_EDITOR
                modelA = evaluationModel ? UnityEditor.AssetDatabase.GetAssetPath(evaluationModel) : null,
                modelB = evaluationModel ? UnityEditor.AssetDatabase.GetAssetPath(opponentB) : null,
#endif
                unity = Application.unityVersion, mapId = environment.MapId, mapVersion = environment.MapVersion,
                spawnLayoutId = environment.SpawnLayoutId, settingsJson = JsonUtility.ToJson(settings),
                movementJson = JsonUtility.ToJson(combatants[0].Movement.Settings),
                shootingJson = JsonUtility.ToJson(combatants[0].ShootingSettings),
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
            if (evaluationModel)
            {
                Time.timeScale = 1;
                Application.runInBackground = previousBackground;
            }
            IsReady = false;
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

        private static bool HasArgument(string key) => Environment.GetCommandLineArgs().Contains(key);
        private static string Argument(string key, string fallback) => Environment.GetCommandLineArgs()
            .FirstOrDefault(a => a.StartsWith(key + "=", StringComparison.Ordinal))?.Substring(key.Length + 1) ?? fallback;

        [Serializable] private sealed class RunManifest
        {
            public string runId, sessionId, schema, unity, mapId, spawnLayoutId, settingsJson, movementJson, shootingJson, codeRevision;
            public int seed, mapVersion;
            public string stage, scene, evaluationModel, modelA, modelB, rewardMode;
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
            public Pose[] starts;
            public double[] firstRecognitionSeconds;
            public float seconds, firstReward, secondReward;
            public PlayerRoundMetrics[] players;
            public ShotSample[] shots;
        }
    }
}
