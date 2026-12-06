"""Read evaluation logs only; never launch Unity, inference, or training."""
import argparse
import json
import math
from pathlib import Path


STAGES = {"combat": ("Combat", 10), "capture-flat": ("CaptureFlat", 20),
          "capture-map": ("CaptureMap", 20), "search": ("Search", 20), "zone": ("Zone", 20)}
SCHEMA = "duel-v3-21-5323-zone"


def read_evaluation(directory, stage):
    directory = Path(directory)
    manifest = json.loads((directory / "manifest.json").read_text())
    name, expected = STAGES[stage]
    if manifest.get("schema") != SCHEMA or manifest.get("curriculumStage") != name or not manifest.get("modelA"):
        raise ValueError("Expected an inference evaluation of the selected curriculum stage")
    rows = [json.loads(line) for line in (directory / "rounds.jsonl").read_text().splitlines() if line.strip()]
    seen = set()
    completed = []
    for row in rows:
        key = (row["runId"], row["sessionId"], row["episodeId"])
        if key in seen or row["schema"] != SCHEMA:
            raise ValueError("Duplicate evaluation round or incompatible observation schema")
        if row["runId"] != manifest["runId"] or row["sessionId"] != manifest["sessionId"]:
            raise ValueError("Round records do not match the session manifest")
        seen.add(key)
        if row["outcome"] == "Aborted":
            continue
        if row["outcome"] not in {"FirstWins", "SecondWins", "Draw"}:
            raise ValueError("Unknown outcome")
        completed.append(row)
    if len(completed) != expected:
        raise ValueError(f"Expected {expected} complete evaluation rounds, got {len(completed)}")
    players = [row["players"][0] for row in completed]
    for player in players:
        for field in ("damageDealt", "zoneDamageReceived", "outsideZoneSeconds"):
            value = player.get(field, 0)
            if not isinstance(value, (int, float)) or not math.isfinite(value) or value < 0:
                raise ValueError(f"Invalid evaluation metric {field}")
        entry = (player.get("capture") or {}).get("firstEntrySeconds", -1)
        if not isinstance(entry, (int, float)) or not math.isfinite(entry) or entry < -1:
            raise ValueError("Invalid first entry time")
    metrics = dict(rounds=len(completed), damaging_rounds=sum(p["damageDealt"] > 0 for p in players),
                   arrivals=sum((p.get("capture") or {}).get("firstEntrySeconds", -1) >= 0 and
                                (stage != "search" or not (p.get("capture") or {}).get("startedInside", False)) for p in players),
                   zone_deaths=sum(bool(p.get("killedByZone")) for p in players),
                   mean_zone_damage=sum(p.get("zoneDamageReceived", 0) for p in players) / expected,
                   mean_outside_seconds=sum(p.get("outsideZoneSeconds", 0) for p in players) / expected)
    return manifest, metrics


def check(stage, directory, combat_directory=None, baseline_directory=None):
    manifest, metrics = read_evaluation(directory, stage)
    failures = []
    if stage == "combat":
        if metrics["damaging_rounds"] < 8:
            failures.append("Combat requires damage in at least 8/10 rounds")
    elif stage in {"capture-flat", "capture-map"}:
        if metrics["arrivals"] < 16:
            failures.append("Capture requires arrival in at least 16/20 rounds")
    else:
        if metrics["damaging_rounds"] < 14:
            failures.append("Search/Zone requires damage in at least 14/20 rounds")
        if stage == "zone" and metrics["zone_deaths"] > 4:
            failures.append("Zone allows at most 4/20 deaths of A from the zone")

    if stage != "combat":
        if combat_directory is None:
            failures.append("A Combat regression evaluation of this model is required")
        else:
            combat, regression = read_evaluation(combat_directory, "combat")
            if combat["modelA"] != manifest["modelA"]:
                failures.append("Combat regression used a different Candidate A")
            opponent = Path(combat.get("modelB") or "").parent.name
            if not opponent.startswith("curriculum-v3-combat-"):
                failures.append("Combat regression must use the saved Combat model as fixed Opponent B")
            if regression["damaging_rounds"] < 8:
                failures.append("The current model did not retain the 8/10 Combat damage criterion")

    if stage == "zone":
        if baseline_directory is None:
            failures.append("A Zone evaluation of the preceding Search model is required as baseline")
        else:
            baseline, before = read_evaluation(baseline_directory, "zone")
            for field in ("scene", "mapId", "mapVersion", "spawnLayoutId", "seed", "zoneJson", "settingsJson", "modelB"):
                if baseline.get(field) != manifest.get(field):
                    failures.append(f"Baseline differs in {field}")
            if baseline["modelA"] == manifest["modelA"]:
                failures.append("Baseline must use the preceding Search model, not the current Zone model")
            if metrics["mean_zone_damage"] > before["mean_zone_damage"] or metrics["mean_outside_seconds"] > before["mean_outside_seconds"]:
                failures.append("Zone damage or time outside increased from the matched baseline")
    return dict(stage=stage, passed=not failures, metrics=metrics, failures=failures)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stage", choices=STAGES)
    parser.add_argument("evaluation", type=Path)
    parser.add_argument("--combat", type=Path)
    parser.add_argument("--baseline", type=Path)
    args = parser.parse_args()
    try:
        result = check(args.stage, args.evaluation, args.combat, args.baseline)
    except (ValueError, KeyError, OSError) as error:
        parser.error(str(error))
    print(json.dumps(result, indent=2))
    raise SystemExit(0 if result["passed"] else 1)


if __name__ == "__main__":
    main()
