using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using UnityEditor;
using UnityEngine;

namespace Reinforce.Training.Tests
{
    public sealed class EvaluationModelSelectionTests
    {
        [Test]
        public void TeamEvaluationCanSwapAnInitializedAgentBetweenModelAndRule()
        {
            var fixture = new GameObject("Team evaluation policy test");
            fixture.SetActive(false);
            try
            {
                Type worldType = Type.GetType("Reinforce.LearningIntegration.TeamTrainingWorld, Assembly-CSharp", true);
                Type arenaType = Type.GetType("Reinforce.LearningIntegration.TeamArenaSession, Assembly-CSharp", true);
                var world = fixture.AddComponent(worldType);
                worldType.GetField("evaluation").SetValue(world, true);
                var candidateField = worldType.GetField("candidateModel");
                var model = AssetDatabase.LoadAssetAtPath(
                    "Assets/김현석/PresentationArchives/Trainer/curriculum-v3-zone-001/DuelPPO.onnx",
                    candidateField.FieldType);
                Assert.IsNotNull(model);
                candidateField.SetValue(world, model);
                var arena = fixture.AddComponent(arenaType);
                arenaType.GetField("world", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(arena, world);
                var configure = arenaType.GetMethod("ConfigurePolicy", BindingFlags.Instance | BindingFlags.NonPublic);

                var participant = new GameObject("Participant");
                participant.transform.SetParent(fixture.transform);
                var behavior = participant.AddComponent<BehaviorParameters>();
                behavior.BrainParameters.VectorObservationSize = 21;
                behavior.BrainParameters.ActionSpec = ActionSpec.MakeDiscrete(5, 3, 2, 3);
                configure.Invoke(arena, new object[] { behavior, 0, 0 });
                participant.AddComponent<Agent>().LazyInitialize();
                Assert.AreEqual(BehaviorType.InferenceOnly, behavior.BehaviorType);

                configure.Invoke(arena, new object[] { behavior, 0, 1 });
                Assert.AreEqual(BehaviorType.HeuristicOnly, behavior.BehaviorType);
                Assert.IsNull(typeof(BehaviorParameters).GetProperty("Model").GetValue(behavior));

                configure.Invoke(arena, new object[] { behavior, 0, 0 });
                Assert.AreEqual(BehaviorType.InferenceOnly, behavior.BehaviorType);
                Assert.AreSame(model, typeof(BehaviorParameters).GetProperty("Model").GetValue(behavior));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(fixture);
                if (Academy.IsInitialized) Academy.Instance.Dispose();
            }
        }

        [Test]
        public void LatestModelUsesNumericRunOrderAndSkipsMissingFinalModelsAndOtherStages()
        {
            string root = Path.Combine(Path.GetTempPath(), "arena-model-selection-" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.IsNull(Find(root, "Combat"));
                AddModel(root, "arena-near-9999");
                AddModel(root, "zone-v2-combat-99999");
                AddModel(root, "zone-v3-combat-smoke");
                AddModel(root, "zone-v3-search-9000");
                Assert.IsNull(Find(root, "Combat"));
                AddModel(root, "zone-v3-combat-999");
                string expected = AddModel(root, "zone-v3-combat-1000");
                Directory.CreateDirectory(Path.Combine(root, "zone-v3-combat-1001", "DuelPPO"));
                File.WriteAllText(Path.Combine(root, "zone-v3-combat-1001", "DuelPPO", "DuelPPO-5000.onnx"), "checkpoint only");
                Assert.AreEqual(expected, Find(root, "Combat"));
                Assert.AreEqual(Path.Combine(root, "zone-v3-search-9000", "DuelPPO.onnx").Replace('\\', '/'), Find(root, "Search"));
                Assert.IsNull(Find(root, "Capture"));
                string navigation = AddModel(root, "zone-v3-capture-001");
                Assert.AreEqual(navigation, Find(root, "Capture"));
                Assert.IsNull(Find(root, "Search-capture"));
                string capture = AddModel(root, "zone-v3-search-capture-001");
                Assert.AreEqual(capture, Find(root, "Search-capture"));
                Assert.AreEqual(Path.Combine(root, "zone-v3-search-9000", "DuelPPO.onnx").Replace('\\', '/'), Find(root, "Search"));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        private static string AddModel(string root, string run)
        {
            string directory = Path.Combine(root, run);
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "DuelPPO.onnx");
            File.WriteAllText(path, "path-selection fixture; not an inference model");
            return path.Replace('\\', '/');
        }

        private static string Find(string root, string stage)
        {
            // Editor integration lives in the predefined assembly, outside this named test assembly.
            Type editor = Type.GetType("Reinforce.LearningIntegration.Editor.OutdoorArenaLearningEditor, Assembly-CSharp-Editor", true);
            return (string)editor.GetMethod("FindLatestEvaluationModelPath", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { root, stage });
        }
    }
}
