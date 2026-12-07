using System;
using System.IO;
using System.Linq;
using Reinforce.Training;
using Unity.InferenceEngine;
using Unity.MLAgents;
using UnityEngine;

namespace Reinforce.LearningIntegration
{
    public enum TeamBaseline { Rule, Individual }

    [Serializable]
    public sealed class TeamRoundRecord
    {
        public int arena, episode, seed, spawnPair, candidateTeam;
        public string outcome, zoneStartMode;
        public double seconds;
        public float spawnScale, zoneStartRadius;
        public int zoneStartOffsetSeconds;
        public float[] health, rewards, combatDamage, zoneDamage, approachReward, outsideSeconds, zoneExposurePenalty;
        public float[] rallyTransitSeconds, rallyTransitDamage;
        public float[] firstEntrySeconds;
        public bool[] startedInside, zoneDeaths;
        public float[] survivalSeconds;
        public int[] shots, actualHits, engagements, coverEngagements;
        public int[] commandTicks, supportCombatTransitions, failedPlans, successfulPlans;
        public int[] rallyDetours, combatCoverMoves, combatCoverArrivals, combatCoverReselections;
    }

    [DefaultExecutionOrder(-10000), DisallowMultipleComponent]
    public sealed class TeamTrainingWorld : MonoBehaviour
    {
        public TeamLesson lesson = TeamLesson.Combat;
        public TeamArenaSession[] arenas;
        public LearningSettings workerSettings;
        public ModelAsset workerModel;
        public string trainingRunId = "team-v1-combat-001";
        public int seed = 42;
        public bool hideOtherArenaVisuals = true;
        [Header("Evaluation: one arena, no Python trainer")]
        public bool evaluation;
        [Tooltip("Zone evaluation only: start with the ring close to the outermost spawn.")]
        public bool zonePressureEvaluation;
        [Tooltip("Offline evaluation only: allow cover detours on rally routes.")]
        public bool coverRallyEvaluation;
        [Tooltip("With Cover Rally Evaluation enabled, allow both teams to use cover detours.")]
        public bool coverRallyBothTeams;
        [Tooltip("Offline preview only: both teams may move to nearby cover after acquiring an opponent.")]
        public bool combatCoverEvaluation;
        public int evaluationRounds = 100;
        public ModelAsset candidateModel, opponentModel;
        public TeamBaseline candidateBaseline = TeamBaseline.Rule, opponentBaseline = TeamBaseline.Rule;
        public TeamDemoPresentation demo;
        [HideInInspector] public string workerIdentity, candidateIdentity, opponentIdentity;
        private bool ready, previousStepping, previousBackground, resetRequested, ownsAcademy;
        private string records;
        private StreamWriter roundWriter;
        private int completed;
        public string Failure { get; private set; }
        public bool IsDemo => demo != null;

        public bool UsesCoverRally(bool isCandidate) =>
            evaluation && coverRallyEvaluation && (isCandidate || coverRallyBothTeams);

        private void Awake()
        {
            try
            {
                string[] arguments = Environment.GetCommandLineArgs();
                const string runPrefix = "--team-run-id=", seedPrefix = "--team-seed=";
                string runArgument = Array.Find(arguments, a => a.StartsWith(runPrefix, StringComparison.Ordinal));
                string seedArgument = Array.Find(arguments, a => a.StartsWith(seedPrefix, StringComparison.Ordinal));
                if (runArgument != null) trainingRunId = runArgument.Substring(runPrefix.Length);
                if (seedArgument != null) seed = int.Parse(seedArgument.Substring(seedPrefix.Length), System.Globalization.CultureInfo.InvariantCulture);
                if (FindObjectsByType<TeamTrainingWorld>(FindObjectsSortMode.None).Length != 1 ||
                    FindObjectsByType<OutdoorArenaLearningSession>(FindObjectsSortMode.None).Length != 0)
                    throw new InvalidOperationException("Exactly one TeamTrainingWorld must own this Academy; remove duel sessions.");
                if (!workerSettings || !workerModel || arenas == null || arenas.Length != (evaluation ? 1 : 16))
                    throw new InvalidOperationException("Assign the frozen Zone model, settings and exactly 16 training arenas (one for evaluation).");
                if (IsDemo && (!evaluation || !candidateModel || !opponentModel))
                    throw new InvalidOperationException("The demo needs offline evaluation and a model for each team.");
                if (!IsDemo && (evaluationRounds < 2 || evaluationRounds % 2 != 0))
                    throw new InvalidOperationException("Evaluation needs an even number of rounds for paired side swaps.");
                if (zonePressureEvaluation && (!evaluation || lesson != TeamLesson.Zone))
                    throw new InvalidOperationException("Zone Pressure Evaluation requires offline evaluation with Lesson=Zone.");
                if (coverRallyEvaluation && !evaluation)
                    throw new InvalidOperationException("Cover Rally Evaluation requires offline evaluation.");
                if (combatCoverEvaluation && !evaluation)
                    throw new InvalidOperationException("Combat Cover Evaluation requires offline evaluation.");
                workerSettings.Validate();
                previousStepping = Academy.Instance.AutomaticSteppingEnabled;
                previousBackground = Application.runInBackground;
                ownsAcademy = true;
                Academy.Instance.AutomaticSteppingEnabled = false;
                Academy.Instance.InferenceSeed = seed;
                UnityEngine.Random.InitState(seed);
                Application.runInBackground = true;
                Academy.Instance.OnEnvironmentReset += RequestReset;
            }
            catch (Exception error) { Fail(error); }
        }

        private void Start()
        {
            if (!ownsAcademy || Failure != null) return;
            try
            {
                if (!evaluation && !Academy.Instance.IsCommunicatorOn)
                    throw new InvalidOperationException("Start the server trainer before Play. Training never falls back to heuristic policies.");
                if (evaluation && Academy.Instance.IsCommunicatorOn)
                    throw new InvalidOperationException("Stop the Python trainer before offline evaluation.");
                for (int i = 0; i < arenas.Length; i++)
                {
                    if (!arenas[i]) throw new InvalidOperationException("Arena reference is missing.");
                    for (int j = 0; j < i; j++)
                        if (Vector3.ProjectOnPlane(arenas[i].transform.position - arenas[j].transform.position, Vector3.up).magnitude < TeamTactics.ArenaSpacing - 1f)
                            throw new InvalidOperationException("Training arenas overlap or have insufficient separation.");
                    arenas[i].Initialize(this, i);
                    if (i > 0 && hideOtherArenaVisuals)
                    {
                        foreach (var renderer in arenas[i].GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
                        foreach (var terrain in arenas[i].GetComponentsInChildren<Terrain>(true))
                        { terrain.drawHeightmap = false; terrain.drawTreesAndFoliage = false; }
                    }
                }
                if (!IsDemo) WriteManifest();
                Academy.Instance.EnvironmentStep();
                resetRequested = false;
                foreach (var arena in arenas) arena.BeginIfNeeded();
                if (IsDemo) demo.Bind(arenas[0]);
                ready = true;
                Debug.Log(IsDemo ? "Outdoor Arena 3v3 demo ready." :
                    $"Team tactics ready: {arenas.Length} arenas, {arenas.Length * 6} characters, 3v3, stage {lesson}. Records: {records}");
            }
            catch (Exception error) { Fail(error); }
        }

        private void FixedUpdate()
        {
            if (!ready || (IsDemo && demo.ShowingResult)) return;
            try
            {
                foreach (var arena in arenas) { arena.BeginIfNeeded(); arena.PrepareDecisions(); }
                // Only this owner advances the Academy: never once per arena or per participant.
                Academy.Instance.EnvironmentStep();
                if (!evaluation)
                {
                    float trainerStage = Academy.Instance.EnvironmentParameters.GetWithDefault("team_stage", -1);
                    if (Math.Abs(trainerStage - (int)lesson) > 0.01f)
                        throw new InvalidOperationException($"Trainer stage {trainerStage} does not match scene stage {(int)lesson}.");
                    if (lesson == TeamLesson.Tactics &&
                        Academy.Instance.EnvironmentParameters.GetWithDefault("team_tactics_revision", 1) != TeamTactics.TacticsRevision)
                        throw new InvalidOperationException($"Use the updated Tactics configuration with team_tactics_revision: {TeamTactics.TacticsRevision}.");
                    if (lesson == TeamLesson.Zone &&
                        Academy.Instance.EnvironmentParameters.GetWithDefault("team_zone_revision", 1) != TeamTactics.ZoneRevision)
                        throw new InvalidOperationException($"Use the updated Zone configuration with team_zone_revision: {TeamTactics.ZoneRevision}.");
                }
                if (resetRequested)
                {
                    resetRequested = false;
                    foreach (var arena in arenas) arena.Interrupt();
                    return;
                }
                foreach (var arena in arenas) arena.Move();
                Physics.SyncTransforms();
                foreach (var arena in arenas) arena.CompleteStep();
                if (evaluation && !IsDemo && arenas.All(a => a.CompletedRounds >= evaluationRounds))
                {
                    ready = false; roundWriter?.Flush();
                    Debug.Log($"Team evaluation completed: {completed} rounds. {records}");
#if UNITY_EDITOR
                    UnityEditor.EditorApplication.isPlaying = false;
#else
                    Application.Quit(0);
#endif
                }
            }
            catch (Exception error) { Fail(error); }
        }

        public void Record(TeamRoundRecord result)
        {
            if (IsDemo)
            {
                demo.ShowResult(result);
                return;
            }
            roundWriter.WriteLine(JsonUtility.ToJson(result));
            roundWriter.Flush(); completed++;
        }

        private void WriteManifest()
        {
#if UNITY_EDITOR
            workerIdentity = DescribeModel(workerModel);
            candidateIdentity = candidateModel ? DescribeModel(candidateModel) : candidateBaseline.ToString();
            opponentIdentity = opponentModel ? DescribeModel(opponentModel) : opponentBaseline.ToString();
#endif
            string run = evaluation ? "team-eval-" + lesson.ToString().ToLowerInvariant() : trainingRunId;
            if (string.IsNullOrWhiteSpace(run) || run.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || run.Contains('/') || run.Contains('\\'))
                throw new InvalidOperationException("Training Run Id must be a simple directory name.");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "김현석/PresentationArchives/06_team"));
            records = Path.Combine(root, run, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(records);
            File.WriteAllText(Path.Combine(records, "manifest.json"), JsonUtility.ToJson(new TeamManifest
            {
                schema = TeamTactics.Schema, stage = lesson.ToString(), evaluation = evaluation, runId = run,
                seed = seed, arenaCount = arenas.Length, participantsPerArena = 6, membersPerTeam = 3,
                worker = workerIdentity, candidate = candidateIdentity, opponent = opponentIdentity,
                fixedDeltaTime = Time.fixedDeltaTime, upperDecisionSeconds = TeamTactics.DecisionSeconds,
                workerDecisionPeriod = workerSettings.decisionPeriod, turnDegreesPerSecond = workerSettings.turnDegreesPerSecond,
                matchSeconds = TeamTactics.MatchSeconds, evaluationRounds = evaluationRounds,
                map = arenas[0].environment.MapId, mapVersion = arenas[0].environment.MapVersion,
                navigation = "NavMesh path + existing CharacterController; frozen PPO after arrival or Autonomous",
                rewardVersion = lesson switch
                {
                    TeamLesson.Tactics => "team-tactics-v3: terminal1 damage0.3 approach0.03-precontact rally-support-yield spawn78-100-mix",
                    TeamLesson.Zone when !evaluation => "team-zone-v3: terminal1 damage0.3 rally-support-yield retreat-edge6 exposure0.01-cap0.15",
                    TeamLesson.Zone or TeamLesson.SelfPlay => "team-zone-v2: terminal1 damage0.3 rally-support-yield retreat-edge6",
                    _ => "team-v1: terminal1 damage0.3 approach0.1-only-Tactics"
                },
                zonePressureEvaluation = zonePressureEvaluation,
                coverRallyEvaluation = coverRallyEvaluation,
                coverRallyBothTeams = coverRallyEvaluation && coverRallyBothTeams,
                combatCoverEvaluation = combatCoverEvaluation,
                combatCoverVersion = combatCoverEvaluation ? TeamCombatCover.Version : 0,
                zoneConfiguration = JsonUtility.ToJson(arenas[0].zone)
            }, true));
            roundWriter = new StreamWriter(Path.Combine(records, "rounds.jsonl"), false);
        }

        private void RequestReset() => resetRequested = true;

#if UNITY_EDITOR
        public static string DescribeModel(ModelAsset model)
        {
            string path = UnityEditor.AssetDatabase.GetAssetPath(model);
            using (var file = File.OpenRead(path))
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return path + "#sha256=" + BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
        }
#endif

        private void Fail(Exception error)
        {
            Failure = error.ToString(); ready = false;
            if (arenas != null) foreach (var arena in arenas) if (arena) arena.Interrupt();
            Debug.LogException(error, this);
            if (Application.isBatchMode) Application.Quit(1);
#if UNITY_EDITOR
            else UnityEditor.EditorApplication.isPlaying = false;
#endif
        }

        private void OnDestroy()
        {
            ready = false;
            roundWriter?.Dispose(); roundWriter = null;
            if (ownsAcademy && Academy.IsInitialized)
            {
                Academy.Instance.OnEnvironmentReset -= RequestReset;
                Academy.Instance.AutomaticSteppingEnabled = previousStepping;
            }
            if (ownsAcademy) Application.runInBackground = previousBackground;
        }

        private void OnGUI()
        {
            if (IsDemo && Failure == null) return;
            GUI.Label(new Rect(15, 15, 900, 70), Failure == null
                ? $"3v3 MA-POCA | {lesson} | Arenas: {arenas?.Length ?? 0} | Completed: {completed}\nFrozen worker: Zone PPO | Upper decisions: 0.5 simulation seconds"
                : "Team training stopped: " + Failure);
        }

        [Serializable]
        private sealed class TeamManifest
        {
            public string schema, stage, runId, worker, candidate, opponent, map, navigation, rewardVersion, zoneConfiguration;
            public bool evaluation, zonePressureEvaluation, coverRallyEvaluation, coverRallyBothTeams, combatCoverEvaluation;
            public int seed, arenaCount, participantsPerArena, membersPerTeam, workerDecisionPeriod, mapVersion, evaluationRounds, combatCoverVersion;
            public float fixedDeltaTime, upperDecisionSeconds, turnDegreesPerSecond, matchSeconds;
        }
    }
}
