import json
import tempfile
import unittest
from pathlib import Path
from reinforce_arena.team_check import SCHEMA, check, read_evaluation


class TeamCheckTests(unittest.TestCase):
    def write(self, path, candidate="learned.onnx#sha256=" + "b" * 64, wins=65):
        path.mkdir()
        manifest = dict(schema=SCHEMA, stage="Tactics", evaluation=True, arenaCount=1, membersPerTeam=3,
                        participantsPerArena=6, worker="frozen.onnx#sha256=" + "a" * 64, candidate=candidate,
                        opponent="Rule", evaluationRounds=100, seed=42, map="test", mapVersion=1,
                        fixedDeltaTime=0.02, upperDecisionSeconds=0.5, workerDecisionPeriod=5,
                        turnDegreesPerSecond=90, matchSeconds=300, navigation="test", rewardVersion="test", zoneConfiguration="{}")
        (path / "manifest.json").write_text(json.dumps(manifest))
        rows = []
        for i in range(100):
            team = i % 2
            winner = team if i < wins else 1 - team
            rows.append(dict(arena=0, episode=i + 1, candidateTeam=team, seed=42, spawnPair=i // 2 % 10,
                             outcome="FirstWins" if winner == 0 else "SecondWins", seconds=30,
                             health=[100] * 6, rewards=[0, 0], combatDamage=[30, 30], zoneDamage=[0, 0],
                             outsideSeconds=[0] * 6, failedPlans=[0, 0], successfulPlans=[20, 20],
                             commandTicks=[1] * 10, firstEntrySeconds=[-1] * 6,
                             survivalSeconds=[30] * 6, shots=[10] * 6, actualHits=[3] * 6,
                             engagements=[3, 3], coverEngagements=[1, 1],
                             zoneDeaths=[False] * 6, startedInside=[False] * 6))
        (path / "rounds.jsonl").write_text("\n".join(json.dumps(row) for row in rows))

    def test_paired_candidate_sides_are_counted_correctly(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "evaluation"; self.write(path)
            _, metrics = read_evaluation(path)
            self.assertEqual(metrics["wins"], 65)
            self.assertEqual(metrics["damaging_rounds"], 100)
            self.assertEqual(metrics["flag_arrival_rounds"], 0)

    def test_promotion_needs_matching_baseline_and_improvement(self):
        with tempfile.TemporaryDirectory() as tmp:
            path, baseline = Path(tmp) / "candidate", Path(tmp) / "baseline"
            self.write(path); self.write(baseline, "Rule", 50)
            self.assertFalse(check(path)["passed"])
            self.assertTrue(check(path, baseline)["passed"])
            manifest = json.loads((baseline / "manifest.json").read_text()); manifest["worker"] = "other.onnx#sha256=" + "c" * 64
            (baseline / "manifest.json").write_text(json.dumps(manifest))
            with self.assertRaisesRegex(ValueError, "same worker"):
                check(path, baseline)

    def test_partial_duplicates_or_nonfinite_results_are_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "evaluation"; self.write(path)
            rows = (path / "rounds.jsonl").read_text().splitlines()
            (path / "rounds.jsonl").write_text("\n".join(rows[:-1]))
            with self.assertRaises(ValueError): read_evaluation(path)
            rows[-1] = rows[0]
            (path / "rounds.jsonl").write_text("\n".join(rows))
            with self.assertRaises(ValueError): read_evaluation(path)
            self.write_nan_row(path)
            with self.assertRaises(ValueError): read_evaluation(path)

    def test_first_physics_tick_after_time_limit_is_a_valid_timeout(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "evaluation"; self.write(path)
            manifest_path = path / "manifest.json"
            manifest = json.loads(manifest_path.read_text())
            manifest["fixedDeltaTime"] = 0.019999992102384567
            manifest_path.write_text(json.dumps(manifest))
            rounds_path = path / "rounds.jsonl"
            rows = [json.loads(line) for line in rounds_path.read_text().splitlines()]
            rows[0]["seconds"] = 300.0198815278709
            rounds_path.write_text("\n".join(json.dumps(row) for row in rows))
            self.assertEqual(read_evaluation(path)[1]["timeouts"], 1)
            rows[0]["seconds"] = 300.0398815199733
            rounds_path.write_text("\n".join(json.dumps(row) for row in rows))
            with self.assertRaisesRegex(ValueError, "Invalid match duration"):
                read_evaluation(path)

    def test_promotion_does_not_compare_standard_and_pressure_modes(self):
        with tempfile.TemporaryDirectory() as tmp:
            candidate, baseline = Path(tmp) / "candidate", Path(tmp) / "baseline"
            self.write(candidate)
            self.write(baseline, "Rule", 50)
            for directory, pressure in ((candidate, True), (baseline, False)):
                path = directory / "manifest.json"
                manifest = json.loads(path.read_text())
                manifest.update(stage="Zone", zonePressureEvaluation=pressure)
                path.write_text(json.dumps(manifest))
            with self.assertRaisesRegex(ValueError, "same worker"):
                check(candidate, baseline)

    def test_promotion_treats_legacy_logs_as_direct_rally(self):
        with tempfile.TemporaryDirectory() as tmp:
            candidate, baseline = Path(tmp) / "candidate", Path(tmp) / "baseline"
            self.write(candidate)
            self.write(baseline, "Rule", 50)
            path = candidate / "manifest.json"
            manifest = json.loads(path.read_text())
            manifest["coverRallyEvaluation"] = False
            path.write_text(json.dumps(manifest))
            self.assertTrue(check(candidate, baseline)["passed"])
            manifest["coverRallyEvaluation"] = True
            path.write_text(json.dumps(manifest))
            with self.assertRaisesRegex(ValueError, "same worker"):
                check(candidate, baseline)

    def test_promotion_distinguishes_candidate_only_and_both_team_cover(self):
        with tempfile.TemporaryDirectory() as tmp:
            candidate, baseline = Path(tmp) / "candidate", Path(tmp) / "baseline"
            self.write(candidate)
            self.write(baseline, "Rule", 50)
            for directory in (candidate, baseline):
                path = directory / "manifest.json"
                manifest = json.loads(path.read_text())
                manifest["coverRallyEvaluation"] = True
                if directory == candidate:
                    manifest["coverRallyBothTeams"] = False
                path.write_text(json.dumps(manifest))
            self.assertTrue(check(candidate, baseline)["passed"])
            path = candidate / "manifest.json"
            manifest = json.loads(path.read_text())
            manifest["coverRallyBothTeams"] = True
            path.write_text(json.dumps(manifest))
            with self.assertRaisesRegex(ValueError, "same worker"):
                check(candidate, baseline)

    def test_combat_cover_is_a_separate_evaluation_condition(self):
        with tempfile.TemporaryDirectory() as tmp:
            candidate, baseline = Path(tmp) / "candidate", Path(tmp) / "baseline"
            self.write(candidate)
            self.write(baseline, "Rule", 50)
            path = candidate / "manifest.json"
            manifest = json.loads(path.read_text())
            manifest["combatCoverEvaluation"] = False
            path.write_text(json.dumps(manifest))
            self.assertTrue(check(candidate, baseline)["passed"])
            manifest["combatCoverEvaluation"] = True
            path.write_text(json.dumps(manifest))
            with self.assertRaisesRegex(ValueError, "same worker"):
                check(candidate, baseline)
            baseline_path = baseline / "manifest.json"
            baseline_settings = json.loads(baseline_path.read_text())
            baseline_settings["combatCoverEvaluation"] = True
            baseline_path.write_text(json.dumps(baseline_settings))
            self.assertTrue(check(candidate, baseline)["passed"])
            manifest["combatCoverVersion"] = 2
            path.write_text(json.dumps(manifest))
            with self.assertRaisesRegex(ValueError, "same worker"):
                check(candidate, baseline)

    def write_nan_row(self, path):
        rows = (path / "rounds.jsonl").read_text().splitlines()
        row = json.loads(rows[0]); row["zoneDamage"] = [float("nan"), 0]
        rows[0] = json.dumps(row)
        (path / "rounds.jsonl").write_text("\n".join(rows))


if __name__ == "__main__":
    unittest.main()
