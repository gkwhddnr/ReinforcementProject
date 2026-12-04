using System;

namespace Reinforce.Training
{
    public enum CurriculumStage { Legacy, Combat, CaptureFlat, CaptureMap, Search, Zone }

    public static class LearningCurriculum
    {
        public static bool IsCapture(CurriculumStage stage) => stage == CurriculumStage.CaptureFlat || stage == CurriculumStage.CaptureMap;
        public static bool IsSearch(CurriculumStage stage) => stage == CurriculumStage.Search || stage == CurriculumStage.Zone;
        public static int EvaluationRounds(CurriculumStage stage) => stage == CurriculumStage.Combat ? 10 : 20;
        public static string Key(CurriculumStage stage) => stage switch
        {
            CurriculumStage.Combat => "combat", CurriculumStage.CaptureFlat => "capture-flat",
            CurriculumStage.CaptureMap => "capture-map", CurriculumStage.Search => "search", CurriculumStage.Zone => "zone",
            _ => throw new ArgumentOutOfRangeException(nameof(stage))
        };
        public static string ScenePath(CurriculumStage stage)
            => $"Assets/김현석/Training/Scenes/Curriculum_{(int)stage:00}_{stage}.unity";
        public static string RunPrefix(CurriculumStage stage) => "curriculum-v3-" + Key(stage) + "-";
        public static bool TrainerMatches(CurriculumStage stage, float received)
            => float.IsFinite(received) && (received == -1f ? stage == CurriculumStage.Legacy : received == (int)stage);

        public static bool Passes(CurriculumStage stage, int rounds, int damagingRounds, int arrivals, int zoneDeaths)
        {
            if (rounds < 0 || damagingRounds < 0 || damagingRounds > rounds || arrivals < 0 || arrivals > rounds || zoneDeaths < 0 || zoneDeaths > rounds)
                throw new ArgumentOutOfRangeException(nameof(rounds));
            if (rounds != EvaluationRounds(stage)) return false;
            return stage switch
            {
                CurriculumStage.Combat => damagingRounds >= 8,
                CurriculumStage.CaptureFlat or CurriculumStage.CaptureMap => arrivals >= 16,
                CurriculumStage.Search => damagingRounds >= 14,
                CurriculumStage.Zone => damagingRounds >= 14 && zoneDeaths <= 4,
                _ => throw new ArgumentOutOfRangeException(nameof(stage))
            };
        }
    }
}
