using System;
using NUnit.Framework;

namespace Reinforce.Training.Tests
{
    public sealed class LearningCurriculumTests
    {
        [Test]
        public void StagesHaveDistinctScenesAndRunPrefixes()
        {
            var scenes = new System.Collections.Generic.HashSet<string>();
            var prefixes = new System.Collections.Generic.HashSet<string>();
            for (int index = 1; index <= 5; index++)
            {
                var stage = (CurriculumStage)index;
                Assert.IsTrue(scenes.Add(LearningCurriculum.ScenePath(stage)));
                Assert.IsTrue(prefixes.Add(LearningCurriculum.RunPrefix(stage)));
            }
            Assert.IsTrue(LearningCurriculum.IsCapture(CurriculumStage.CaptureFlat));
            Assert.IsTrue(LearningCurriculum.IsCapture(CurriculumStage.CaptureMap));
            Assert.IsTrue(LearningCurriculum.IsSearch(CurriculumStage.Search));
            Assert.IsTrue(LearningCurriculum.IsSearch(CurriculumStage.Zone));
        }

        [Test]
        public void StageHandshakeRejectsWrongSceneAndMissingCurriculumParameters()
        {
            Assert.IsTrue(LearningCurriculum.TrainerMatches(CurriculumStage.Legacy, -1));
            Assert.IsTrue(LearningCurriculum.TrainerMatches(CurriculumStage.CaptureFlat, 2));
            Assert.IsFalse(LearningCurriculum.TrainerMatches(CurriculumStage.CaptureFlat, -1));
            Assert.IsFalse(LearningCurriculum.TrainerMatches(CurriculumStage.Legacy, 2));
            Assert.IsFalse(LearningCurriculum.TrainerMatches(CurriculumStage.Search, 5));
            Assert.IsFalse(LearningCurriculum.TrainerMatches(CurriculumStage.Legacy, float.NaN));
        }

        [Test]
        public void GatesRequireCompleteEvaluationsAndTheActualTask()
        {
            Assert.IsFalse(LearningCurriculum.Passes(CurriculumStage.Combat, 9, 9, 0, 0));
            Assert.IsFalse(LearningCurriculum.Passes(CurriculumStage.Combat, 10, 7, 0, 0));
            Assert.IsTrue(LearningCurriculum.Passes(CurriculumStage.Combat, 10, 8, 0, 0));
            foreach (var stage in new[] { CurriculumStage.CaptureFlat, CurriculumStage.CaptureMap })
            {
                Assert.IsFalse(LearningCurriculum.Passes(stage, 20, 20, 15, 0));
                Assert.IsTrue(LearningCurriculum.Passes(stage, 20, 0, 16, 0));
            }
            Assert.IsFalse(LearningCurriculum.Passes(CurriculumStage.Search, 20, 13, 20, 0));
            Assert.IsTrue(LearningCurriculum.Passes(CurriculumStage.Search, 20, 14, 0, 0));
            Assert.IsFalse(LearningCurriculum.Passes(CurriculumStage.Zone, 20, 14, 20, 5));
            Assert.IsTrue(LearningCurriculum.Passes(CurriculumStage.Zone, 20, 14, 0, 4));
            Assert.Throws<ArgumentOutOfRangeException>(() => LearningCurriculum.Passes(CurriculumStage.Zone, 20, 21, 0, 0));
        }
    }
}
