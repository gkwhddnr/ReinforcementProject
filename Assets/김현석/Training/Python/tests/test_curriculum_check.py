import json
from pathlib import Path

import pytest
import yaml

from reinforce_arena.curriculum_check import STAGES, check, read_evaluation


def evaluation(root, stage, *, model="current", damaging=0, arrivals=0, deaths=0, zone_damage=0, outside=0, opponent="fixed"):
    path = root / (stage + "-" + str(len(list(root.iterdir()))))
    path.mkdir()
    name, rounds = STAGES[stage]
    model_path = lambda run: f"Assets/김현석/PresentationArchives/Trainer/{run}/DuelPPO.onnx"
    manifest = dict(schema="duel-v3-21-5323-zone", curriculumStage=name, modelA=model_path(model),
                    modelB=model_path(opponent), runId="eval", sessionId=path.name, seed=42,
                    scene=stage, zoneJson="same", settingsJson="same")
    (path / "manifest.json").write_text(json.dumps(manifest))
    rows = [dict(runId="eval", sessionId=path.name, episodeId=i+1, schema=manifest["schema"], outcome="FirstWins",
                 players=[dict(damageDealt=10 if i < damaging else 0, killedByZone=i < deaths,
                               zoneDamageReceived=zone_damage, outsideZoneSeconds=outside,
                               capture=dict(firstEntrySeconds=2 if i < arrivals else -1))]) for i in range(rounds)]
    (path / "rounds.jsonl").write_text("\n".join(json.dumps(row) for row in rows))
    return path


def test_capture_needs_success_and_same_model_combat_regression(tmp_path):
    main = evaluation(tmp_path, "capture-flat", arrivals=16)
    assert not check("capture-flat", main)["passed"]
    regression = evaluation(tmp_path, "combat", damaging=8, opponent="curriculum-v3-combat-001")
    assert check("capture-flat", main, regression)["passed"]
    wrong = evaluation(tmp_path, "combat", model="other", damaging=10, opponent="curriculum-v3-combat-001")
    assert not check("capture-flat", main, wrong)["passed"]


def test_zone_requires_matched_baseline_and_no_increase_in_zone_metrics(tmp_path):
    main = evaluation(tmp_path, "zone", damaging=14, deaths=4, zone_damage=15, outside=3)
    regression = evaluation(tmp_path, "combat", damaging=8, opponent="curriculum-v3-combat-001")
    assert not check("zone", main, regression)["passed"]
    baseline = evaluation(tmp_path, "zone", model="previous", zone_damage=20, outside=4)
    assert check("zone", main, regression, baseline)["passed"]
    worse = evaluation(tmp_path, "zone", damaging=14, deaths=4, zone_damage=25, outside=3)
    assert not check("zone", worse, regression, baseline)["passed"]
    mismatch = json.loads((baseline / "manifest.json").read_text())
    mismatch["seed"] = 7
    (baseline / "manifest.json").write_text(json.dumps(mismatch))
    assert not check("zone", main, regression, baseline)["passed"]


def test_search_does_not_count_spawning_inside_as_arrival(tmp_path):
    path = evaluation(tmp_path, "search", damaging=14, arrivals=20)
    records = path / "rounds.jsonl"
    rows = [json.loads(line) for line in records.read_text().splitlines()]
    rows[0]["players"][0]["capture"]["startedInside"] = True
    records.write_text("\n".join(json.dumps(row) for row in rows))
    _, metrics = read_evaluation(path, "search")
    assert metrics["arrivals"] == 19
    regression = evaluation(tmp_path, "combat", damaging=8, opponent="curriculum-v3-combat-001")
    assert check("search", path, regression)["passed"]


def test_rejects_incomplete_duplicate_and_nonfinite_records(tmp_path):
    path = evaluation(tmp_path, "combat", damaging=8)
    assert check("combat", path)["passed"]
    records = path / "rounds.jsonl"
    lines = records.read_text().splitlines()
    records.write_text("\n".join(lines[:-1]))
    with pytest.raises(ValueError, match="complete"):
        read_evaluation(path, "combat")
    records.write_text("\n".join(lines + [lines[0]]))
    with pytest.raises(ValueError, match="Duplicate"):
        read_evaluation(path, "combat")
    row = json.loads(lines[0]);row["players"][0]["outsideZoneSeconds"] = float("nan")
    records.write_text("\n".join([json.dumps(row)] + lines[1:]))
    with pytest.raises(ValueError, match="metric"):
        read_evaluation(path, "combat")


def test_five_configs_and_scenes_share_schema_and_match_stage_handshake():
    root = Path(__file__).resolve().parents[2]
    for number, (key, (name, _)) in enumerate(STAGES.items(), 1):
        data = yaml.safe_load((root / f"Data/curriculum-{key}.yaml").read_text())
        settings = data["behaviors"]["DuelPPO"]
        assert settings["trainer_type"] == "arena_ppo"
        assert settings["network_settings"]["hidden_units"] == 128
        assert settings["network_settings"]["num_layers"] == 2
        assert settings["network_settings"]["normalize"] is False
        assert (settings.get("self_play") is None) == name.startswith("Capture")
        assert data["environment_parameters"]["curriculum_stage"] == number
        assert f"--arena-stage=Curriculum:{name}" in data["env_settings"]["env_args"]
        scene = root / f"Scenes/Curriculum_{number:02}_{name}.unity"
        text = scene.read_text()
        assert f"curriculumStage: {number}" in text
        # Other scenes can retain user-entered evaluation run IDs.
        if key == "search":
            assert "trainingRunId: curriculum-v3-search-002" in text
            assert "  candidateA: {fileID: 0}" in text
            assert "  opponentB: {fileID: 0}" in text
            assert settings["max_steps"] == 200000
            assert settings["checkpoint_interval"] == 5000
        assert Path(str(scene) + ".meta").exists()
