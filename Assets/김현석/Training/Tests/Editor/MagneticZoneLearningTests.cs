using System;
using System.Collections;
using System.Linq;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using Reinforce.Decision;
using Reinforcement.Shooting;
using Unity.MLAgents;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Reinforce.Training.Tests
{
    public sealed class MagneticZoneLearningTests
    {
        private static Type ZoneType => Type.GetType("ReinProject.Landscape.ArenaMagneticZone, Assembly-CSharp", true);
        private static Type SessionType => Type.GetType("Reinforce.LearningIntegration.OutdoorArenaLearningSession, Assembly-CSharp", true);
        private static object Call(Component c, string name, params object[] args) => c.GetType().GetMethod(name).Invoke(c, args);
        private static T Read<T>(Component c, string name) => (T)c.GetType().GetProperty(name).GetValue(c);

        [Test]
        public void ZoneObservationsNormalizeAndClearDisabledStateAtomically()
        {
            var frame = LearningShellTests.ValidFrame();
            frame.ZoneEnabled = frame.ZoneShrinking = frame.ZoneOutside = true;
            frame.ZoneLocalCenter = new Vector3(-55, float.NaN, 220);
            frame.ZoneInitialRadius = 110;
            frame.ZoneRadius = 55;
            frame.ZoneTargetRadius = 27.5f;
            frame.ZonePhaseRemainingSeconds = 5;
            frame.ZonePhaseDurationSeconds = 10;
            var values = new float[ObservationFrame.Size];
            frame.WriteTo(values);
            CollectionAssert.AreEqual(new[] { 1f, -0.5f, 1f, 0.5f, 0.25f, 0.5f, 1f, 1f }, values.Skip(13).ToArray());
            frame.ZoneOutside = false;
            frame.WriteTo(values);
            Assert.AreEqual(0f, values[20]);
            frame.ZoneOutside = true;
            var before = (float[])values.Clone();
            frame.ZoneRadius = float.NaN;
            Assert.Throws<ArgumentException>(() => frame.WriteTo(values));
            CollectionAssert.AreEqual(before, values);
            frame.ZoneEnabled = false;
            frame.WriteTo(values);
            CollectionAssert.AreEqual(new float[8], values.Skip(13).ToArray());
            Assert.Throws<ArgumentException>(() => frame.WriteTo(new float[13]));
            Assert.Throws<ArgumentException>(() => frame.WriteTo(new float[20]));
        }

        [Test]
        public void ZoneClockMatchesSmallArenaScheduleAndDisabledZoneDoesNotAdvance()
        {
            var root = new GameObject("Zone clock test");
            try
            {
                var zone = root.AddComponent(ZoneType);
                var data = new SerializedObject(zone);
                data.FindProperty("_initialRadius").intValue = 110;
                data.FindProperty("_damagePerTick").intValue = 0;
                var phases = data.FindProperty("_phases");
                phases.arraySize = 4;
                for (int i = 0; i < 4; i++)
                {
                    phases.GetArrayElementAtIndex(i).FindPropertyRelative("shrinkSeconds").intValue = 15;
                    phases.GetArrayElementAtIndex(i).FindPropertyRelative("waitSeconds").intValue = new[] { 12, 10, 8, 0 }[i];
                }
                data.ApplyModifiedPropertiesWithoutUndo();
                Call(zone, "ResetZone");
                ZoneType.GetProperty("LearningControlled").SetValue(zone, true);
                int[] times = { 15, 27, 42, 52, 67, 75, 90 };
                float[] radii = { 82.5f, 82.5f, 55, 55, 27.5f, 27.5f, 0 };
                for (int step = 1; step <= 4500; step++)
                {
                    Call(zone, "StepSimulation", 0.02f, 1, step * 0.02d, Array.Empty<ShotActor>());
                    int index = Array.IndexOf(times, step / 50);
                    if (step % 50 == 0 && index >= 0)
                        Assert.AreEqual(radii[index], Read<float>(zone, "CurrentRadius"), 0.001f);
                }
                Assert.IsTrue(Read<bool>(zone, "IsCompleted"));
                Call(zone, "ResetZone");
                Assert.AreEqual(110, Read<float>(zone, "CurrentRadius"));
                Assert.AreEqual(15, Read<float>(zone, "PhaseRemainingSeconds"));
                ZoneType.GetProperty("ZoneEnabled").SetValue(zone, false);
                Call(zone, "StepSimulation", 1f, 2, 1d, Array.Empty<ShotActor>());
                Assert.AreEqual(110, Read<float>(zone, "CurrentRadius"));
                Assert.IsFalse((bool)Call(zone, "IsOutside", Vector3.one * 1000));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [UnityTest]
        public IEnumerator SearchZoneUsesOwnedClockSettlesBothDeathsAndResetsWithoutLeakingDamage()
        {
            yield return new EnterPlayMode();
            SceneManager.sceneLoaded += ConfigureOffline;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
                    "Assets/김현석/Training/Scenes/OutdoorArenaLearning_Search.unity", new LoadSceneParameters(LoadSceneMode.Single));
            }
            finally { SceneManager.sceneLoaded -= ConfigureOffline; }
            var session = (Component)UnityEngine.Object.FindFirstObjectByType(SessionType);
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (!Read<bool>(session, "IsReady") && Read<string>(session, "Failure") == null && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(Read<bool>(session, "IsReady"), Read<string>(session, "Failure"));
            var zone = session.GetComponent(ZoneType);
            Assert.IsTrue(Read<bool>(zone, "ZoneEnabled"));
            Assert.IsTrue(Read<bool>(zone, "LearningControlled"));
            var first = Read<DecisionAgent>(session, "FirstAgent");
            var second = Read<DecisionAgent>(session, "SecondAgent");
            Assert.IsTrue(first.GetComponent<LearningBridge>().TryReadObservation(out var frame));
            Assert.IsTrue(frame.ZoneEnabled);
            Assert.AreEqual(110, frame.ZoneRadius);
            Assert.IsNotNull(Read<DuelMetrics>(session, "Metrics").Players[0].capture);
            var data = new SerializedObject(zone);
            data.FindProperty("_initialRadius").intValue = 1;
            data.FindProperty("_finalRadius").intValue = 0;
            data.FindProperty("_damagePerTick").intValue = 100;
            data.FindProperty("_damageIntervalSeconds").floatValue = 0.1f;
            data.ApplyModifiedPropertiesWithoutUndo();
            Call(zone, "ResetZone");
            Vector3 originalPosition = first.transform.position;
            Vector3 center = Read<Vector3>(zone, "ZoneCenter");
            try
            {
                foreach (float distance in new[] { 0f, 1f, 2f })
                {
                    first.transform.position = center + new Vector3(distance, 9f, 0f);
                    Assert.IsTrue(first.GetComponent<LearningBridge>().TryReadObservation(out frame));
                    bool outside = (bool)Call(zone, "IsOutside", first.transform.position);
                    Assert.AreEqual(distance > 1f, outside);
                    Assert.AreEqual(outside, frame.ZoneOutside);
                    var sensor = new Unity.MLAgents.Sensors.VectorSensor(ObservationFrame.Size);
                    first.CollectObservations(sensor);
                    var values = (System.Collections.Generic.IReadOnlyList<float>)sensor.GetType()
                        .GetMethod("GetObservations", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(sensor, null);
                    Assert.AreEqual(21, values.Count);
                    Assert.AreEqual(outside ? 1f : 0f, values[20]);
                }
                ZoneType.GetProperty("ZoneEnabled").SetValue(zone, false);
                Assert.IsTrue(first.GetComponent<LearningBridge>().TryReadObservation(out frame));
                Assert.IsFalse(frame.ZoneOutside);
            }
            finally
            {
                first.transform.position = originalPosition;
                ZoneType.GetProperty("ZoneEnabled").SetValue(zone, true);
            }
            // Unity continues its FixedUpdates, but a paused session must not advance the zone.
            for (int i = 0; i < 10; i++) yield return null;
            Assert.AreEqual(1, Read<float>(zone, "CurrentRadius"));
            Assert.IsTrue(first.GetComponent<ShotActor>().Alive);
            for (int i = 0; i < 5; i++) Call(session, "StepSimulation");
            Assert.AreEqual(1, Read<int>(session, "CompletedRounds"));
            Assert.IsFalse(first.GetComponent<ShotActor>().Alive);
            Assert.IsFalse(second.GetComponent<ShotActor>().Alive);
            var metrics = Read<DuelMetrics>(session, "Metrics");
            foreach (var player in metrics.Players)
            {
                Assert.AreEqual(100, player.zoneDamageReceived);
                Assert.AreEqual(-0.4f, player.zonePenalty, 0.00001f);
                Assert.AreEqual(0, player.damageReceived);
                Assert.AreEqual(0, player.damageDealt);
                Assert.IsTrue(player.killedByZone);
                Assert.Greater(player.outsideZoneSeconds, 0);
            }
            string records = Read<string>(session, "RecordsPath");
            Assert.That(File.ReadAllText(records), Does.Contain("\"outcome\":\"Draw\""));
            Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(records), "manifest.json")), Does.Contain("zoneJson"));
            Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(records), "manifest.json")), Does.Contain("search-flag-capture-v1"));
            Call(session, "StepSimulation");
            Assert.AreEqual(2, Read<int>(session, "EpisodeId"));
            Assert.IsTrue(first.GetComponent<ShotActor>().Alive);
            Assert.AreEqual(0, metrics.Players[0].zoneDamageReceived);
            Assert.AreEqual(0, metrics.Players[1].zonePenalty);
            Assert.AreEqual(-1f, metrics.Players[0].capture.firstEntrySeconds);
            Assert.AreEqual(0f, metrics.Players[0].capture.reward);
            Assert.Greater(Read<float>(zone, "CurrentRadius"), 0.99f);
            ((Behaviour)session).enabled = false;
            float stopped = Read<float>(zone, "CurrentRadius");
            for (int i = 0; i < 10; i++) yield return null;
            Assert.AreEqual(stopped, Read<float>(zone, "CurrentRadius"));
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator CaptureLessonExposesFlagDirectionAndEndsOnArrivalWithoutCombat()
        {
            yield return new EnterPlayMode();
            SceneManager.sceneLoaded += ConfigureOffline;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
                    "Assets/김현석/Training/Scenes/OutdoorArenaLearning_Capture.unity", new LoadSceneParameters(LoadSceneMode.Single));
            }
            finally { SceneManager.sceneLoaded -= ConfigureOffline; }
            var session = (Component)UnityEngine.Object.FindFirstObjectByType(SessionType);
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (!Read<bool>(session, "IsReady") && Read<string>(session, "Failure") == null && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(Read<bool>(session, "IsReady"), Read<string>(session, "Failure"));
            var visualType = Type.GetType("Reinforce.LearningIntegration.CapturePointVisual, Assembly-CSharp", true);
            var visual = session.GetComponentInChildren(visualType);
            Assert.IsNotNull(visual);
            var line = visual.GetComponent<LineRenderer>();
            Assert.IsTrue(line.loop);
            Assert.IsTrue(line.useWorldSpace);
            Assert.AreEqual(96, line.positionCount);
            Assert.AreEqual(0, visual.GetComponents<Collider>().Length);
            Vector3 center = Read<Vector3>(session.GetComponent(ZoneType), "ZoneCenter");
            for (int i = 0; i < line.positionCount; i++)
            {
                Vector3 point = line.GetPosition(i);
                Assert.AreEqual(CapturePointRound.Radius,
                    new Vector2(point.x - center.x, point.z - center.z).magnitude, 0.001f);
            }
            var first = Read<DecisionAgent>(session, "FirstAgent");
            var second = Read<DecisionAgent>(session, "SecondAgent");
            Assert.IsFalse(first.AllowFire);
            Assert.AreEqual(Unity.MLAgents.Policies.BehaviorType.HeuristicOnly,
                second.GetComponent<Unity.MLAgents.Policies.BehaviorParameters>().BehaviorType);
            Assert.IsTrue(first.GetComponent<LearningBridge>().TryReadObservation(out var frame));
            Assert.IsTrue(frame.ZoneEnabled);
            var observations = new float[Reinforce.Decision.ObservationFrame.Size];
            frame.WriteTo(observations);
            Assert.Greater(Mathf.Abs(observations[14]) + Mathf.Abs(observations[15]), 0f);
            Assert.IsFalse(frame.HasTarget);
            Assert.IsFalse(frame.CanFire);
            var zone = session.GetComponent(ZoneType);
            Assert.IsTrue(Read<bool>(zone, "IsCompleted"));
            first.transform.position = Read<Vector3>(zone, "ZoneCenter") + new Vector3(5f, 5f, 0f);
            Call(session, "StepSimulation");
            Assert.AreEqual(1, Read<int>(session, "CompletedRounds"));
            var metrics = Read<DuelMetrics>(session, "Metrics");
            Assert.GreaterOrEqual(metrics.Players[0].capture.firstEntrySeconds, 0f);
            Assert.AreEqual(0, metrics.Players[0].shots);
            Assert.AreEqual(0f, metrics.Players[0].zoneDamageReceived);
            string records = Read<string>(session, "RecordsPath");
            Assert.That(File.ReadAllText(records), Does.Contain("\"captureSuccess\":true"));
            Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(records), "manifest.json")), Does.Contain("capture-navigation-v1"));
            Call(session, "StepSimulation");
            Assert.AreEqual(2, Read<int>(session, "EpisodeId"));
            Assert.AreEqual(-1f, metrics.Players[0].capture.firstEntrySeconds);
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator FlatCurriculumBuildsPrivateFlatGroundAndReachesTheFlag()
        {
            yield return new EnterPlayMode();
            SceneManager.sceneLoaded += ConfigureOffline;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
                    "Assets/김현석/Training/Scenes/Curriculum_02_CaptureFlat.unity", new LoadSceneParameters(LoadSceneMode.Single));
            }
            finally { SceneManager.sceneLoaded -= ConfigureOffline; }
            var session = (Component)UnityEngine.Object.FindFirstObjectByType(SessionType);
            double deadline = EditorApplication.timeSinceStartup + 30;
            while (!Read<bool>(session, "IsReady") && Read<string>(session, "Failure") == null && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(Read<bool>(session, "IsReady"), Read<string>(session, "Failure"));
            Assert.AreEqual(CurriculumStage.CaptureFlat, Read<CurriculumStage>(session, "Stage"));
            var flatMetrics = Read<DuelMetrics>(session, "Metrics");
            Assert.AreEqual(12f, flatMetrics.Players[0].capture.initialDistance, 0.05f);
            var setupType = Type.GetType("Reinforce.LearningIntegration.FlatCaptureArena, Assembly-CSharp", true);
            Assert.IsTrue(Read<bool>(session.GetComponent(setupType), "IsReady"));
            var environmentType = Type.GetType("ReinProject.Landscape.ArenaEnvironment, Assembly-CSharp", true);
            var ground = Read<TerrainCollider>(session.GetComponent(environmentType), "TerrainCollider");
            TerrainData runtimeData = ground.terrainData;
            Assert.AreEqual("Capture Flat Runtime", runtimeData.name);
            Assert.AreEqual("", AssetDatabase.GetAssetPath(runtimeData));
            foreach (float height in runtimeData.GetHeights(0, 0, 33, 33)) Assert.AreEqual(0f, height);
            var first = Read<DecisionAgent>(session, "FirstAgent");
            first.transform.position = new Vector3(5f, 0f, 0f);
            Call(session, "StepSimulation");
            Assert.AreEqual(1, Read<int>(session, "CompletedRounds"));
            Assert.That(File.ReadAllText(Read<string>(session, "RecordsPath")), Does.Contain("\"captureSuccess\":true"));
            Assert.AreEqual(5f, flatMetrics.Players[0].capture.closestDistance, 0.05f);
            string manifest = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Read<string>(session, "RecordsPath")), "manifest.json"));
            Assert.That(manifest, Does.Contain(FlatCaptureProgress.RewardVersion));
            yield return new ExitPlayMode();
            Assert.IsFalse(runtimeData);
        }

        private static void ConfigureOffline(Scene scene, LoadSceneMode mode)
        {
            var session = UnityEngine.Object.FindFirstObjectByType(SessionType);
            var options = new SerializedObject(session);
            options.FindProperty("usePythonPolicy").boolValue = false;
            options.FindProperty("automaticSimulation").boolValue = false;
            options.FindProperty("trainingRunId").stringValue = "zone-offline-test";
            options.ApplyModifiedPropertiesWithoutUndo();
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            if (EditorApplication.isPlaying) yield return new ExitPlayMode();
            if (Academy.IsInitialized) Academy.Instance.Dispose();
        }
    }
}
