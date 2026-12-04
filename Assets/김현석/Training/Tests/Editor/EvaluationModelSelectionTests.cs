using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;

namespace Reinforce.Training.Tests
{
    public sealed class EvaluationModelSelectionTests
    {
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
