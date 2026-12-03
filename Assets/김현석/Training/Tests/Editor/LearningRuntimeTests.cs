using System;
using System.Collections;
using System.IO;
using System.Linq;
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
    public sealed class LearningRuntimeTests
    {
        [Test]
        public void MovementModeIsExclusiveAndNewObservationsAreValidated()
        {
            var sprint = new DecisionAction(1, 0, 0, 1);
            var crouch = new DecisionAction(1, 0, 1, 2);
            Assert.IsTrue(sprint.Sprint);
            Assert.IsFalse(sprint.Crouch);
            Assert.IsTrue(crouch.Crouch);
            Assert.IsFalse(crouch.Sprint);
            Assert.Throws<ArgumentOutOfRangeException>(() => new DecisionAction(0, 0, 0, 3));
            var frame = LearningShellTests.ValidFrame();
            frame.IsCrouching = frame.CanFire = true;
            frame.CurrentAccuracy = 0.8f;
            var values = new float[ObservationFrame.Size];
            frame.WriteTo(values);
            CollectionAssert.AreEqual(new[] { 1f, 1f, 0.8f }, values.Skip(10).Take(3).ToArray());
            frame.CurrentAccuracy = float.NaN;
            Assert.Throws<ArgumentException>(() => frame.WriteTo(values));
        }

        [Test]
        public void FixedStepsReachExactlyThreeHundredSecondsWithoutAccumulatingFloatDrift()
        {
            var episode = new DuelEpisode();
            episode.Begin();
            for (int i = 0; i < 14999; i++) Assert.IsFalse(episode.Advance(0.02f));
            Assert.IsTrue(episode.Advance(0.02f));
            Assert.AreEqual(300f, episode.ElapsedSeconds);
        }

        [Test]
        public void MetricsCountActualDamageAndRequireContinuousCover()
        {
            var settings = ScriptableObject.CreateInstance<LearningSettings>();
            try
            {
                var metrics = new DuelMetrics();
                metrics.Begin(1, 1, 2);
                metrics.Record(new ShotSample { EpisodeId = 1, ShooterId = 1, TargetId = 2,
                    HitActorId = 2, AppliedDamage = 5f, Time = 1d }, 2f);
                for (int i = 0; i < 6; i++) metrics.SampleCover(0, 1d + i * 0.1d, true, settings);
                Assert.AreEqual(1, metrics.Players[0].coverEngagements);
                metrics.SampleCover(0, 1.7d, true, settings);
                Assert.AreEqual(1, metrics.Players[0].coverEngagements);
                Assert.AreEqual(5f, metrics.Players[0].damageDealt);
                Assert.AreEqual(5f, metrics.Players[1].damageReceived);
                Assert.AreEqual(1, metrics.Players[0].engagements);
                metrics.SampleCover(1, 1d, true, settings);
                metrics.SampleCover(1, 1.4d, true, settings);
                Assert.AreEqual(0, metrics.Players[1].coverEngagements);
                metrics.ObserveLife(3f, false, true);
                metrics.ObserveLife(4f, false, true);
                Assert.AreEqual(3f, metrics.Players[0].survivalSeconds);
                Assert.AreEqual(4f, metrics.Players[1].survivalSeconds);
                Assert.AreEqual(0.4f * 0.05f + 0.1f * 3f / 300f + 0.2f * (1f - 1f / 300f),
                    metrics.CalculateBonus(0, 100f, 100f, settings), 0.00001f);
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [UnityTest]
        public IEnumerator PythonModeWithoutTrainerDoesNotStartOrRecordARound()
        {
            yield return new EnterPlayMode();
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("Python policy requires a connected trainer"));
            yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
                "Assets/김현석/Training/Scenes/OutdoorArenaLearning.unity", new LoadSceneParameters(LoadSceneMode.Single));
            Type type = Type.GetType("Reinforce.LearningIntegration.OutdoorArenaLearningSession, Assembly-CSharp", true);
            var session = UnityEngine.Object.FindFirstObjectByType(type);
            double deadline = EditorApplication.timeSinceStartup + 5d;
            while (type.GetProperty("Failure").GetValue(session) == null && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.That((string)type.GetProperty("Failure").GetValue(session), Does.Contain("connected trainer"));
            Assert.IsFalse((bool)type.GetProperty("IsReady").GetValue(session));
            Assert.IsNull(type.GetProperty("RecordsPath").GetValue(session));
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator OwnedSceneRunsBodyActionsDrawSettlementAndFixedRespawn()
        {
            yield return new EnterPlayMode();
            Type type = Type.GetType("Reinforce.LearningIntegration.OutdoorArenaLearningSession, Assembly-CSharp", true);
            SceneManager.sceneLoaded += SelectOfflinePolicy;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(
                    "Assets/김현석/Training/Scenes/OutdoorArenaLearning.unity", new LoadSceneParameters(LoadSceneMode.Single));
            }
            finally { SceneManager.sceneLoaded -= SelectOfflinePolicy; }
            var session = (Component)UnityEngine.Object.FindFirstObjectByType(type);
            type.GetProperty("AutomaticSimulation").SetValue(session, false);
            double deadline = EditorApplication.timeSinceStartup + 5d;
            while (!(bool)type.GetProperty("IsReady").GetValue(session) && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue((bool)type.GetProperty("IsReady").GetValue(session), (string)type.GetProperty("Failure").GetValue(session));
            var first = (DecisionAgent)type.GetProperty("FirstAgent").GetValue(session);
            var second = (DecisionAgent)type.GetProperty("SecondAgent").GetValue(session);
            Assert.AreEqual(ObservationFrame.Size, first.GetComponent<Unity.MLAgents.Policies.BehaviorParameters>().BrainParameters.VectorObservationSize);
            first.SetHeuristicAction(1, 2, 1, 2);
            Quaternion before = first.transform.rotation;
            type.GetMethod("StepSimulation").Invoke(session, null);
            type.GetMethod("StepSimulation").Invoke(session, null);
            Assert.Greater(Quaternion.Angle(before, first.transform.rotation), 0f);
            var bridge = first.GetComponent<LearningBridge>();
            Assert.IsTrue(bridge.TryReadObservation(out var frame));
            Assert.IsTrue(frame.IsCrouching);
            Assert.IsTrue(frame.CurrentAccuracy >= 0f && frame.CurrentAccuracy <= 1f);
            var movement = first.GetComponent(Type.GetType("Reinforce.Movement.PlayerMovementController, Assembly-CSharp", true));
            Vector3 direction = (Vector3)movement.GetType().GetMethod("GetWorldMoveDirection").Invoke(movement, new object[] { Vector2.up });
            Assert.Less(Vector3.Distance(direction, first.transform.forward), 0.0001f);
            foreach (var agent in new[] { first, second })
                agent.GetComponent<ShotActor>().ReceiveDamage(new DamageRequest { Amount = 1000f });
            type.GetMethod("StepSimulation").Invoke(session, null);
            Assert.AreEqual(1, (int)type.GetProperty("CompletedRounds").GetValue(session));
            string path = (string)type.GetProperty("RecordsPath").GetValue(session);
            Assert.AreEqual("offline-test", Directory.GetParent(Path.GetDirectoryName(path)).Name);
            string manifest = File.ReadAllText(Path.Combine(Path.GetDirectoryName(path), "manifest.json"));
            Assert.That(manifest, Does.Contain("\"mapId\": \"outdoor-arena-small\""));
            Assert.That(manifest, Does.Contain("\"spawnLayoutId\": \"outdoor-small-fixed-ab-01\""));
            Assert.That(File.ReadAllText(path), Does.Contain("\"outcome\":\"Draw\""));
            type.GetMethod("StepSimulation").Invoke(session, null);
            Assert.AreEqual(2, (int)type.GetProperty("EpisodeId").GetValue(session));
            Assert.IsTrue(first.GetComponent<ShotActor>().Alive);
            Assert.IsTrue(second.GetComponent<ShotActor>().Alive);
            Assert.IsTrue(bridge.TryReadObservation(out frame));
            Assert.IsFalse(frame.IsCrouching);
            Assert.IsNull(type.GetProperty("Failure").GetValue(session));
            yield return new ExitPlayMode();
        }

        private static void SelectOfflinePolicy(Scene scene, LoadSceneMode mode)
        {
            Type type = Type.GetType("Reinforce.LearningIntegration.OutdoorArenaLearningSession, Assembly-CSharp", true);
            var options = new SerializedObject(UnityEngine.Object.FindFirstObjectByType(type));
            options.FindProperty("usePythonPolicy").boolValue = false;
            options.FindProperty("trainingRunId").stringValue = "offline-test";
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
