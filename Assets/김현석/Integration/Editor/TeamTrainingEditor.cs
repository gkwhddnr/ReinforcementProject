using System;
using System.IO;
using System.Linq;
using Reinforce.Integration;
using Reinforce.Movement;
using Reinforce.Training;
using ReinProject.Landscape;
using Unity.AI.Navigation;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Reinforce.LearningIntegration.Editor
{
    public static class TeamTrainingEditor
    {
        public const string Root = "Assets/김현석/Training";
        public const string EvaluationScene = Root + "/Scenes/Team_00_Evaluation.unity";
        private const string Geometry = Root + "/Prefabs/TeamArena.prefab";
        private const string Combatant = Root + "/Prefabs/TeamCombatant.prefab";
        private const string Worker = "Assets/김현석/PresentationArchives/Trainer/curriculum-v3-zone-001/DuelPPO.onnx";

        public static string Key(TeamLesson lesson) => lesson.ToString().ToLowerInvariant();
        public static string ScenePath(TeamLesson lesson) => $"{Root}/Scenes/Team_{(int)lesson:00}_{lesson}_16.unity";

        [MenuItem("Tools/Reinforcement/Team/Create 16-arena scenes")]
        public static void CreateAll()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play before creating scenes.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (!AssetDatabase.LoadAssetAtPath<ModelAsset>(Worker)) throw new FileNotFoundException("Download the validated Zone 001 ONNX first.", Worker);
            if (!AssetDatabase.IsValidFolder(Root + "/Prefabs")) AssetDatabase.CreateFolder(Root, "Prefabs");
            CreateCombatant();
            CreateGeometry();
            foreach (TeamLesson lesson in Enum.GetValues(typeof(TeamLesson))) CreateScene(lesson, false);
            CreateScene(TeamLesson.SelfPlay, true);
            AssetDatabase.SaveAssets();
            ValidateAll();
            EditorSceneManager.OpenScene(ScenePath(TeamLesson.Combat));
            Debug.Log("Created four 16-arena 3v3 training scenes and one single-arena evaluation scene. Play was not started.");
        }

        private static void CreateCombatant()
        {
            string source = "Assets/이용현/Movement/Prefabs/Player_Combat_Integrated.prefab";
            var root = PrefabUtility.LoadPrefabContents(source);
            try
            {
                foreach (var component in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    var serialized = new SerializedObject(component);
                    foreach (string property in new[] { "showDebugHUD", "enableDemoControls", "enableDemoReset", "showTracers", "showGUI" })
                    {
                        var field = serialized.FindProperty(property);
                        if (field != null && field.propertyType == SerializedPropertyType.Boolean) field.boolValue = false;
                    }
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                PrefabUtility.SaveAsPrefabAsset(root, Combatant);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        private static void CreateGeometry()
        {
            var scene = EditorSceneManager.OpenScene(Root + "/Scenes/Curriculum_05_Zone.unity");
            var original = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<OutdoorArenaLearningSession>(true)).Single();
            var serialized = new SerializedObject(original);
            var root = original.gameObject;
            var flag = (Transform)serialized.FindProperty("captureFlag").objectReferenceValue;
            var positions = serialized.FindProperty("searchPositions");
            var source = new Vector3[positions.arraySize];
            for (int i = 0; i < source.Length; i++) source[i] = root.transform.InverseTransformPoint(positions.GetArrayElementAtIndex(i).vector3Value);
            if (source.Length != 52) throw new InvalidOperationException("Expected 16 training + 10 held-out spawn pairs.");
            foreach (var player in root.GetComponentsInChildren<PlayerMovementController>(true)) Object.DestroyImmediate(player.gameObject);
            foreach (var camera in root.GetComponentsInChildren<Camera>(true)) if (camera) Object.DestroyImmediate(camera.gameObject);
            foreach (var canvas in root.GetComponentsInChildren<Canvas>(true)) if (canvas) Object.DestroyImmediate(canvas.gameObject);
            foreach (var light in root.GetComponentsInChildren<Light>(true)) if (light) Object.DestroyImmediate(light.gameObject);
            foreach (var component in root.GetComponentsInChildren<MonoBehaviour>(true))
                if (component && !(component is ArenaEnvironment) && !(component is ArenaMagneticZone) &&
                    !(component is NavMeshSurface) && !(component is NavMeshLink))
                    Object.DestroyImmediate(component);
            // The CharacterController executor does not implement ladder/off-mesh traversal.
            foreach (var link in root.GetComponentsInChildren<NavMeshLink>(true)) Object.DestroyImmediate(link);
            foreach (var agent in root.GetComponentsInChildren<NavMeshAgent>(true)) Object.DestroyImmediate(agent);
            var arena = root.AddComponent<TeamArenaSession>();
            arena.environment = root.GetComponent<ArenaEnvironment>();
            arena.zone = root.GetComponent<ArenaMagneticZone>();
            arena.surface = root.GetComponentInChildren<NavMeshSurface>(true);
            arena.flag = flag;
            arena.combatantPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(Combatant);
            arena.trainingSpawns = source.Take(32).ToArray();
            arena.evaluationSpawns = source.Skip(32).ToArray();
            arena.combatSpawns = CloseSpawns(arena, 7.5f, 0);
            arena.combatEvaluationSpawns = CloseSpawns(arena, 8.5f, 30);
            PrefabUtility.SaveAsPrefabAsset(root, Geometry);
            // Creation is always from the owned scene; source scenes and their shared terrain/navmesh data are not saved.
        }

        private static Vector3[] CloseSpawns(TeamArenaSession arena, float radius, float yaw)
        {
            var result = new Vector3[12];
            var filter = new NavMeshQueryFilter { agentTypeID = arena.surface.agentTypeID, areaMask = NavMesh.AllAreas };
            var terrain = arena.environment.TerrainCollider;
            for (int i = 0; i < 6; i++)
                for (int team = 0; team < 2; team++)
                {
                    float angle = (i * 60 + yaw + team * 180) * Mathf.Deg2Rad;
                    Vector3 point = arena.flag.position + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius;
                    Vector3 local = point - terrain.transform.position;
                    point.y = terrain.transform.position.y + terrain.terrainData.GetInterpolatedHeight(
                        Mathf.Clamp01(local.x / terrain.terrainData.size.x), Mathf.Clamp01(local.z / terrain.terrainData.size.z));
                    if (!NavMesh.SamplePosition(point, out var hit, 3f, filter)) throw new InvalidOperationException("Close combat spawn is outside the navigation mesh.");
                    result[i * 2 + team] = arena.transform.InverseTransformPoint(hit.position);
                }
            return result;
        }

        private static void CreateScene(TeamLesson lesson, bool evaluation)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("Team Training World");
            var world = root.AddComponent<TeamTrainingWorld>();
            world.lesson = lesson; world.evaluation = evaluation;
            world.trainingRunId = lesson switch
            {
                TeamLesson.Tactics => "team-v1-tactics-003",
                TeamLesson.Zone => "team-v1-zone-003",
                _ => $"team-v1-{Key(lesson)}-001"
            };
            world.workerSettings = AssetDatabase.LoadAssetAtPath<LearningSettings>(OutdoorArenaLearningEditor.SettingsPath);
            world.workerModel = AssetDatabase.LoadAssetAtPath<ModelAsset>(Worker);
            world.workerIdentity = Worker;
            world.arenas = new TeamArenaSession[evaluation ? 1 : 16];
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Geometry);
            for (int i = 0; i < world.arenas.Length; i++)
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                instance.name = $"Arena {i + 1:00} - 3 vs 3";
                instance.transform.SetParent(root.transform, false);
                instance.transform.position = new Vector3(i % 4 * TeamTactics.ArenaSpacing, 0, i / 4 * TeamTactics.ArenaSpacing);
                var arena = instance.GetComponent<TeamArenaSession>();
                world.arenas[i] = arena;
                var zone = new SerializedObject(arena.zone);
                zone.FindProperty("_zoneCenter").vector3Value = new Vector3(arena.flag.position.x, 0, arena.flag.position.z);
                zone.FindProperty("_zoneEnabled").boolValue = lesson >= TeamLesson.Zone;
                zone.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.RecordPrefabInstancePropertyModifications(arena.zone);
            }
            var camera = new GameObject("Arena 01 Camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.transform.position = new Vector3(0, 140, -85);
            camera.transform.LookAt(world.arenas[0].flag.position);
            camera.orthographic = true; camera.orthographicSize = 115; camera.farClipPlane = 400;
            var light = new GameObject("Directional Light").AddComponent<Light>();
            light.type = LightType.Directional; light.intensity = 1.2f;
            light.transform.rotation = Quaternion.Euler(55, -35, 0);
            if (!EditorSceneManager.SaveScene(scene, evaluation ? EvaluationScene : ScenePath(lesson)))
                throw new IOException("Could not save team scene.");
        }

        [MenuItem("Tools/Reinforcement/Team/1 Open Combat 16")]
        public static void OpenCombat() => Open(TeamLesson.Combat);
        [MenuItem("Tools/Reinforcement/Team/2 Open Tactics 16")]
        public static void OpenTactics() => Open(TeamLesson.Tactics);
        [MenuItem("Tools/Reinforcement/Team/3 Open Zone 16")]
        public static void OpenZone() => Open(TeamLesson.Zone);
        [MenuItem("Tools/Reinforcement/Team/4 Open SelfPlay 16")]
        public static void OpenSelfPlay() => Open(TeamLesson.SelfPlay);

        [MenuItem("Tools/Reinforcement/Team/Validate scenes and spawn paths (no Play)")]
        public static void ValidateAll()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play first.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            int layouts = 0;
            foreach (TeamLesson lesson in Enum.GetValues(typeof(TeamLesson)))
            {
                var scene = EditorSceneManager.OpenScene(ScenePath(lesson));
                var world = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<TeamTrainingWorld>(true)).Single();
                if (world.lesson != lesson || world.evaluation || world.arenas.Length != 16 || !world.workerModel || !world.workerSettings)
                    throw new InvalidOperationException("Team scene contract mismatch.");
                for (int i = 0; i < 16; i++)
                {
                    var arena = world.arenas[i];
                    if (!arena || !arena.environment.TryPrepare(2f, 0.5f, out string failure))
                        throw new InvalidOperationException($"Arena {i} environment validation failed.");
                    if (Mathf.Abs(arena.zone.ZoneCenter.x - arena.flag.position.x) > 0.01f ||
                        Mathf.Abs(arena.zone.ZoneCenter.z - arena.flag.position.z) > 0.01f)
                        throw new InvalidOperationException("Zone offset does not match arena.");
                    arena.ValidateSpawnLayout(i % (lesson == TeamLesson.Combat ? 6 : 16), false, i, lesson); layouts++;
                    for (int j = 0; j < i; j++) if (Vector3.Distance(arena.transform.position, world.arenas[j].transform.position) < TeamTactics.ArenaSpacing - 1)
                        throw new InvalidOperationException("Arena grid overlaps.");
                }
                for (int i = 0; i < 64; i++) { world.arenas[0].ValidateSpawnLayout(i % (lesson == TeamLesson.Combat ? 6 : 16), false, i, lesson); layouts++; }
                if (lesson is TeamLesson.Tactics or TeamLesson.Zone)
                    for (int i = 64; i < 128; i++)
                    {
                        world.arenas[0].ValidateSpawnLayout(i % 16, false, i, lesson);
                        layouts++;
                    }
                for (int i = 0; i < 50; i++) { world.arenas[0].ValidateSpawnLayout(i % (lesson == TeamLesson.Combat ? 6 : 10), true, i, lesson); layouts++; }
            }
            var evaluation = EditorSceneManager.OpenScene(EvaluationScene);
            var evaluator = evaluation.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<TeamTrainingWorld>(true)).Single();
            if (!evaluator.evaluation || evaluator.arenas.Length != 1) throw new InvalidOperationException("Evaluation scene must contain one arena.");
            var coverSettings = (evaluator.coverRallyEvaluation, evaluator.coverRallyBothTeams);
            try
            {
                foreach (bool enabled in new[] { false, true })
                    foreach (bool both in new[] { false, true })
                    {
                        evaluator.coverRallyEvaluation = enabled;
                        evaluator.coverRallyBothTeams = both;
                        if (evaluator.UsesCoverRally(true) != enabled || evaluator.UsesCoverRally(false) != (enabled && both))
                            throw new InvalidOperationException("Cover rally mode routes to the wrong team.");
                    }
            }
            finally
            {
                (evaluator.coverRallyEvaluation, evaluator.coverRallyBothTeams) = coverSettings;
            }
            int rallyDetours = Enumerable.Range(0, 50).Sum(i => evaluator.arenas[0].ValidateRallyCover(i));
            if (rallyDetours == 0 || rallyDetours == 300)
                throw new InvalidOperationException("Expected both cover detours and direct routes among the 300 evaluation spawn positions.");
            Debug.Log($"RALLY_COVER_VALIDATION_PASSED: {rallyDetours} cover detours; {300 - rallyDetours} direct routes.");
            var (combatCover, alternatives) = evaluator.arenas[0].ValidateCombatCover();
            if (combatCover == 0 || combatCover == 64)
                throw new InvalidOperationException("Expected both nearby cover and regular combat around the objective.");
            if (alternatives == 0 || alternatives == combatCover)
                throw new InvalidOperationException("Expected the recent-cover cost to allow both reuse and alternatives.");
            Debug.Log($"COMBAT_COVER_VALIDATION_PASSED: {combatCover} cover routes; {alternatives} changed after a recent visit; {combatCover - alternatives} kept their original spot.");
            Debug.Log($"TEAM_VALIDATION_PASSED: four scenes x 16 arenas; {layouts} six-person spawn/path layouts; one evaluation scene. No Play/inference/training.");
        }

        private static void Open(TeamLesson lesson)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.OpenScene(ScenePath(lesson));
        }

        [MenuItem("Tools/Reinforcement/Team/Evaluate assigned models (100 rounds)")]
        public static void Evaluate()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (SceneManager.GetActiveScene().path != EvaluationScene) { EditorSceneManager.OpenScene(EvaluationScene); return; }
            var world = Object.FindFirstObjectByType<TeamTrainingWorld>();
            if (!world || !world.evaluation) throw new InvalidOperationException("Open the team evaluation scene.");
            EditorSceneManager.SaveScene(world.gameObject.scene);
            Time.timeScale = 20;
            EditorApplication.EnterPlaymode();
        }

        [MenuItem("Tools/Reinforcement/Team/Build current training scene for Linux")]
        public static void BuildLinux()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play first.");
            var world = Object.FindFirstObjectByType<TeamTrainingWorld>();
            if (!world) throw new InvalidOperationException("Open a team scene first.");
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            world.workerIdentity = TeamTrainingWorld.DescribeModel(world.workerModel);
            world.candidateIdentity = world.candidateModel ? TeamTrainingWorld.DescribeModel(world.candidateModel) : world.candidateBaseline.ToString();
            world.opponentIdentity = world.opponentModel ? TeamTrainingWorld.DescribeModel(world.opponentModel) : world.opponentBaseline.ToString();
            EditorSceneManager.SaveScene(world.gameObject.scene);
            string directory = "Builds/TeamTactics/" + Key(world.lesson);
            Directory.CreateDirectory(directory);
            var result = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { world.gameObject.scene.path }, locationPathName = directory + "/TeamTactics.x86_64",
                target = BuildTarget.StandaloneLinux64, options = BuildOptions.None
            });
            if (result.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded) throw new InvalidOperationException("Linux build failed.");
        }
    }
}
