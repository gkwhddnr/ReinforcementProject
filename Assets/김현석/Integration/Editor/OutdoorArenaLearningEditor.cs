using System.IO;
using System.Linq;
using Reinforce.Training;
using ReinProject.Landscape;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Reinforce.LearningIntegration.Editor
{
    public static class OutdoorArenaLearningEditor
    {
        public const string ScenePath = "Assets/김현석/Training/Scenes/OutdoorArenaLearning.unity";
        public const string SettingsPath = "Assets/김현석/Training/Data/OutdoorArenaLearning.asset";
        private const string SourceScenePath = "Assets/하종욱/Landscape/Scenes/OutdoorArenaSmall.unity";

        [MenuItem("Tools/Reinforcement/Evaluate Combat A vs B (10 rounds)")]
        public static void EvaluateCombat() => Evaluate("Combat");

        [MenuItem("Tools/Reinforcement/Evaluate Search A vs B (20 rounds)")]
        public static void EvaluateSearch() => Evaluate("Search");

        [MenuItem("Tools/Reinforcement/Evaluate Capture (20 rounds)")]
        public static void EvaluateCapture() => Evaluate("Capture");

        private static void Evaluate(string stage)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode ||
                !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.OpenScene(ScenePath.Replace(".unity", "_" + stage + ".unity"));
            var session = Object.FindFirstObjectByType<OutdoorArenaLearningSession>();
            if (!session) throw new System.InvalidOperationException("The evaluation scene has no learning session.");
            var serialized = new SerializedObject(session);
            var candidate = serialized.FindProperty("candidateA");
            string modelStage = stage == "Search" && serialized.FindProperty("useCapturePoint").boolValue ? stage + "-capture" : stage;
            if (!candidate.objectReferenceValue)
            {
                string path = FindLatestEvaluationModelPath("Assets/김현석/PresentationArchives/Trainer", modelStage);
                if (path == null)
                {
                    Debug.LogError($"No zone-v3-{modelStage.ToLowerInvariant()}-<number>/DuelPPO.onnx found. Download the trained model or assign Candidate A.");
                    return;
                }
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var model = AssetDatabase.LoadAssetAtPath<Unity.InferenceEngine.ModelAsset>(path);
                if (!model) throw new System.InvalidOperationException($"Could not import evaluation model: {path}");
                candidate.objectReferenceValue = model;
                serialized.ApplyModifiedProperties();
                EditorSceneManager.MarkSceneDirty(session.gameObject.scene);
                if (!EditorSceneManager.SaveScene(session.gameObject.scene))
                    throw new IOException("Could not save the automatic evaluation model assignment.");
                Debug.Log($"Evaluation Candidate A automatically assigned: {path}");
            }
            SessionState.SetBool("Arena.EvaluateCombat", true);
            EditorApplication.EnterPlaymode();
        }

        public static string FindLatestEvaluationModelPath(string trainerRoot, string stage)
        {
            if (!Directory.Exists(trainerRoot)) return null;
            string prefix = "zone-v3-" + stage.ToLowerInvariant() + "-";
            // Numeric run IDs are portable across machines; checkout timestamps are not training dates.
            return Directory.EnumerateDirectories(trainerRoot, prefix + "*")
                .Select(path => new { Path = path, Number = int.TryParse(Path.GetFileName(path).Substring(prefix.Length), out int number) ? number : -1 })
                .Where(run => run.Number >= 0)
                .OrderByDescending(run => run.Number)
                .Select(run => Path.Combine(run.Path, "DuelPPO.onnx").Replace('\\', '/'))
                .FirstOrDefault(File.Exists);
        }

        [MenuItem("Tools/Reinforcement/Create or Open Learning Scene")]
        public static void CreateOrOpen()
        {
            if (EditorApplication.isPlaying) throw new System.InvalidOperationException("Stop Play Mode before editing the learning scene.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (File.Exists(ScenePath))
            {
                EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                return;
            }
            CreateFromSource();
        }

        private static void CreateFromSource()
        {
            var settings = AssetDatabase.LoadAssetAtPath<LearningSettings>(SettingsPath);
            if (!settings)
            {
                settings = ScriptableObject.CreateInstance<LearningSettings>();
                AssetDatabase.CreateAsset(settings, SettingsPath);
            }
            if (!AssetDatabase.IsValidFolder("Assets/김현석/Training/Scenes"))
                AssetDatabase.CreateFolder("Assets/김현석/Training", "Scenes");
            var source = EditorSceneManager.OpenScene(SourceScenePath, OpenSceneMode.Single);
            var arena = Object.FindFirstObjectByType<ArenaSpawnManager>();
            if (!arena) throw new System.InvalidOperationException("The arena scene has no spawn manager.");
            var session = arena.GetComponent<OutdoorArenaLearningSession>();
            if (!session) session = arena.gameObject.AddComponent<OutdoorArenaLearningSession>();
            session.Configure(arena, settings);
            EnablePythonPolicy();
            if (!EditorSceneManager.SaveScene(source, ScenePath, saveAsCopy: true))
                throw new IOException($"Could not save the learning scene to {ScenePath}.");
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }

        public static void OpenPythonEnvironment()
        {
            string stage = System.Array.Find(System.Environment.GetCommandLineArgs(), a => a.StartsWith("--arena-stage="))?.Substring(14);
            if (stage == null) CreateOrOpen();
            else if (stage == "Combat" || stage == "Search" || stage == "Final" || stage == "Capture")
                EditorSceneManager.OpenScene(ScenePath.Replace(".unity", "_" + stage + ".unity"));
            else throw new System.ArgumentException("arena-stage must be Combat, Search, Final, or Capture.");
            EditorApplication.isPlaying = true;
        }

        [MenuItem("Tools/Reinforcement/Upgrade Learning Scenes To Zone v2")]
        public static void UpgradeZoneLearningScenes()
        {
            if (EditorApplication.isPlaying) throw new System.InvalidOperationException("Stop Play Mode before upgrading scenes.");
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.OpenScene(SourceScenePath);
            var source = Object.FindFirstObjectByType<ArenaMagneticZone>();
            if (!source) throw new System.InvalidOperationException("Source arena has no magnetic zone configuration.");
            string configuration = JsonUtility.ToJson(source);
            foreach (string stage in new[] { "", "_Combat", "_Search", "_Final" })
            {
                string path = ScenePath.Replace(".unity", stage + ".unity");
                var scene = EditorSceneManager.OpenScene(path);
                var session = Object.FindFirstObjectByType<OutdoorArenaLearningSession>();
                if (!session) throw new System.InvalidOperationException($"Missing session in {path}");
                var zone = session.GetComponent<ArenaMagneticZone>();
                if (!zone) zone = session.gameObject.AddComponent<ArenaMagneticZone>();
                // Preserve the owned Search capture curriculum when upgrading other learning scenes.
                if (stage != "_Search" || !new SerializedObject(session).FindProperty("useCapturePoint").boolValue)
                    JsonUtility.FromJsonOverwrite(configuration, zone);
                zone.ZoneEnabled = stage == "_Search" || stage == "_Final";
                var serialized = new SerializedObject(session);
                // The old 13/20-input models cannot run against the 21-input contract.
                serialized.FindProperty("candidateA").objectReferenceValue = null;
                serialized.FindProperty("opponentB").objectReferenceValue = null;
                serialized.FindProperty("usePythonPolicy").boolValue = true;
                serialized.FindProperty("trainingRunId").stringValue = "";
                serialized.ApplyModifiedPropertiesWithoutUndo();
                EditorSceneManager.MarkSceneDirty(scene);
                if (!EditorSceneManager.SaveScene(scene)) throw new IOException($"Could not save {path}");
            }
            AssetDatabase.SaveAssets();
        }

        [InitializeOnLoadMethod]
        private static void InstallBatchExit()
        {
            if (!Application.isBatchMode || System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "--arena-python") < 0)
                return;
            // Editor callbacks are lost on domain reload; SessionState survives the Play/Edit transition.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredPlayMode) SessionState.SetBool("ArenaBatchPlayed", true);
            };
            EditorApplication.update += () =>
            {
                if (SessionState.GetBool("ArenaBatchPlayed", false) &&
                    !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling)
                    EditorApplication.Exit(0);
            };
        }

        [MenuItem("Tools/Reinforcement/Enable Python Policy In Learning Scene")]
        public static void EnablePythonPolicy()
        {
            if (EditorApplication.isPlaying) throw new System.InvalidOperationException("Stop Play Mode before changing policy mode.");
            var session = Object.FindFirstObjectByType<OutdoorArenaLearningSession>();
            if (!session) throw new System.InvalidOperationException("Open the owned learning scene first.");
            var serialized = new SerializedObject(session);
            serialized.FindProperty("usePythonPolicy").boolValue = true;
            serialized.ApplyModifiedProperties();
            EditorSceneManager.MarkSceneDirty(session.gameObject.scene);
        }
    }
}
