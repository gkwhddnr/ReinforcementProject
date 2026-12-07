"""Read 3v3 evaluation JSON only. Never start Unity, inference or training."""
import argparse
import json
import math
from pathlib import Path

SCHEMA = "team-v1-65-5-zone-worker21"
STAGES = {"Combat", "Tactics", "Zone", "SelfPlay"}


def _identity(value):
    if value in {"Rule", "Individual"}:
        return value
    if not isinstance(value, str):
        raise ValueError("Missing model identity")
    path, separator, digest = value.rpartition("#sha256=")
    if not path or not separator or len(digest) != 64 or any(c not in "0123456789abcdef" for c in digest.lower()):
        raise ValueError("Model identity needs its recorded SHA-256")
    return digest.lower()


def _numbers(row, key, size, minimum=0):
    values = row.get(key)
    if (not isinstance(values, list) or len(values) != size
            or any(isinstance(v, bool) or not isinstance(v, (int, float))
                   or not math.isfinite(v) or v < minimum for v in values)):
        raise ValueError(f"Invalid {key}")
    return values


def read_evaluation(directory):
    directory = Path(directory)
    manifest = json.loads((directory / "manifest.json").read_text())
    if (manifest.get("schema") != SCHEMA or manifest.get("stage") not in STAGES
            or manifest.get("evaluation") is not True or manifest.get("arenaCount") != 1
            or manifest.get("membersPerTeam") != 3 or manifest.get("participantsPerArena") != 6
            or not all(manifest.get(k) for k in ("worker", "candidate", "opponent"))):
        raise ValueError("Expected a complete single-arena 3v3 team evaluation manifest")
    expected = manifest.get("evaluationRounds")
    required = ("seed", "map", "mapVersion", "fixedDeltaTime", "upperDecisionSeconds", "workerDecisionPeriod",
                "turnDegreesPerSecond", "matchSeconds", "navigation", "rewardVersion", "zoneConfiguration")
    if any(key not in manifest or manifest[key] is None for key in required):
        raise ValueError("Evaluation manifest is missing reproducibility settings")
    match_seconds, fixed_step = manifest["matchSeconds"], manifest["fixedDeltaTime"]
    if (match_seconds != 300 or isinstance(fixed_step, bool) or not isinstance(fixed_step, (int, float))
            or not math.isfinite(fixed_step) or fixed_step <= 0):
        raise ValueError("Invalid match timing configuration")
    # Unity settles the round on the first physics tick at or beyond the time limit.
    last_tick = max(match_seconds, math.ceil((match_seconds - 0.00001) / fixed_step) * fixed_step)
    for key in ("worker", "candidate", "opponent"):
        _identity(manifest[key])
    if isinstance(expected, bool) or not isinstance(expected, int) or expected < 100 or expected % 2:
        raise ValueError("Evaluation needs at least 100 rounds with paired side swaps")
    rows = [json.loads(line) for line in (directory / "rounds.jsonl").read_text().splitlines() if line.strip()]
    if len(rows) != expected:
        raise ValueError(f"Expected {expected} completed rounds, got {len(rows)}")
    wins = losses = damaging = zone_deaths = arrivals = timeouts = 0
    damage = zone_damage = outside = failed = successful = 0.0
    commands = [0] * 5
    survival = shots = hits = engagements = covered = 0.0
    for index, row in enumerate(rows):
        team = index % 2
        if (row.get("arena") != 0 or row.get("episode") != index + 1
                or row.get("candidateTeam") != team or row.get("seed") != manifest.get("seed")):
            raise ValueError("Round IDs, seeds or paired candidate sides do not match")
        if team == 1 and row.get("spawnPair") != rows[index - 1].get("spawnPair"):
            raise ValueError("Paired evaluation rounds must use the same spawn layout")
        if row.get("outcome") not in {"FirstWins", "SecondWins", "Draw"}:
            raise ValueError("Invalid completed outcome")
        seconds = row.get("seconds")
        if isinstance(seconds, bool) or not isinstance(seconds, (int, float)) or not math.isfinite(seconds) or not 0 < seconds <= last_tick + 0.0001:
            raise ValueError("Invalid match duration")
        _numbers(row, "health", 6)
        lifetimes = _numbers(row, "survivalSeconds", 6)
        shot_counts, hit_counts = _numbers(row, "shots", 6), _numbers(row, "actualHits", 6)
        pair_counts, cover_counts = _numbers(row, "engagements", 2), _numbers(row, "coverEngagements", 2)
        if (any(v > seconds + 0.001 for v in lifetimes)
                or any(h > s for h, s in zip(hit_counts, shot_counts))
                or any(c > e for c, e in zip(cover_counts, pair_counts))):
            raise ValueError("Inconsistent survival, hit or cover counters")
        survival += sum(lifetimes[team * 3:team * 3 + 3])
        shots += sum(shot_counts[team * 3:team * 3 + 3])
        hits += sum(hit_counts[team * 3:team * 3 + 3])
        engagements += pair_counts[team]
        covered += cover_counts[team]
        _numbers(row, "rewards", 2, -1.3001)
        dealt = _numbers(row, "combatDamage", 2)[team]
        damage += dealt
        damaging += dealt > 0
        zone_damage += _numbers(row, "zoneDamage", 2)[team]
        outside += sum(_numbers(row, "outsideSeconds", 6)[team * 3:team * 3 + 3])
        failed += _numbers(row, "failedPlans", 2)[team]
        successful += _numbers(row, "successfulPlans", 2)[team]
        ticks = _numbers(row, "commandTicks", 10)
        for command in range(5):
            commands[command] += ticks[team * 5 + command]
        entries = _numbers(row, "firstEntrySeconds", 6, -1)
        for key in ("zoneDeaths", "startedInside"):
            if (not isinstance(row.get(key), list) or len(row[key]) != 6
                    or any(type(v) is not bool for v in row[key])):
                raise ValueError(f"Invalid {key}")
        zone_deaths += any(row["zoneDeaths"][team * 3:team * 3 + 3])
        arrivals += any(not row["startedInside"][i] and entries[i] >= 0 for i in range(team * 3, team * 3 + 3))
        timeouts += seconds >= 299.9999
        if row["outcome"] != "Draw":
            winner = 0 if row["outcome"] == "FirstWins" else 1
            wins += winner == team
            losses += winner != team
    return manifest, dict(rounds=expected, wins=wins, losses=losses, draws=expected - wins - losses,
                          win_rate=wins / expected, damaging_rounds=damaging, timeouts=timeouts,
                          mean_damage=damage / expected, zone_death_rounds=zone_deaths,
                          mean_zone_damage=zone_damage / expected, mean_outside_seconds=outside / expected,
                          flag_arrival_rounds=arrivals, path_failure_rate=failed / max(1, failed + successful),
                          mean_survival_seconds=survival / (expected * 3), shots=shots, actual_hits=hits,
                          accuracy=hits / shots if shots else None,
                          cover_engagement_ratio=covered / engagements if engagements else None,
                          command_ticks=commands)


def check(directory, baseline_directory=None):
    manifest, metrics = read_evaluation(directory)
    failures = []
    if metrics["damaging_rounds"] < math.ceil(0.8 * metrics["rounds"]):
        failures.append("Actual combat damage is required in at least 80% of rounds")
    if metrics["path_failure_rate"] > 0.05:
        failures.append("Navigation plan failure rate exceeds 5%; fix the executor/spawns before more training")
    baseline = None
    if manifest["stage"] != "Combat":
        if baseline_directory is None:
            failures.append("Tactics/Zone/SelfPlay promotion requires a matched fixed-opponent baseline evaluation")
        else:
            other, baseline = read_evaluation(baseline_directory)
            fields = ("schema", "stage", "seed", "evaluationRounds", "map", "mapVersion",
                      "fixedDeltaTime", "upperDecisionSeconds", "workerDecisionPeriod", "turnDegreesPerSecond",
                      "matchSeconds", "navigation", "rewardVersion", "zoneConfiguration", "zonePressureEvaluation")
            baseline_cover_version, candidate_cover_version = (
                setting.get("combatCoverVersion", 1 if setting.get("combatCoverEvaluation") else 0)
                for setting in (other, manifest)
            )
            if (any(other.get(key) != manifest.get(key) for key in fields)
                    or any(other.get(key, False) != manifest.get(key, False)
                           for key in ("coverRallyEvaluation", "coverRallyBothTeams", "combatCoverEvaluation"))
                    or baseline_cover_version != candidate_cover_version
                    or any(_identity(other[key]) != _identity(manifest[key]) for key in ("worker", "opponent"))):
                raise ValueError("Baseline must use the same worker, opponent, stage, seed, map and settings")
            if _identity(other["candidate"]) == _identity(manifest["candidate"]):
                raise ValueError("Baseline and learned candidate must be different policies")
            if metrics["win_rate"] < 0.55 or metrics["win_rate"] < baseline["win_rate"] + 0.05 - 1e-9:
                failures.append("Require >=55% wins and >=5 percentage points over the baseline")
    if manifest["stage"] in {"Zone", "SelfPlay"}:
        if metrics["zone_death_rounds"] > math.floor(0.2 * metrics["rounds"]):
            failures.append("Zone deaths occurred in more than 20% of rounds")
        if baseline is not None and metrics["mean_zone_damage"] > baseline["mean_zone_damage"] + 10:
            failures.append("Mean team zone damage increased by more than 10 HP over baseline")
    return dict(passed=not failures, stage=manifest["stage"], candidate=manifest["candidate"],
                metrics=metrics, baseline=baseline, failures=failures,
                note="Operational promotion criteria, not proof of convergence or statistical significance")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory")
    parser.add_argument("--baseline")
    args = parser.parse_args()
    try:
        result = check(args.directory, args.baseline)
    except (ValueError, OSError, KeyError, TypeError) as error:
        parser.exit(2, f"Invalid evaluation: {error}\n")
    print(json.dumps(result, ensure_ascii=False, indent=2))
    raise SystemExit(0 if result["passed"] else 1)


if __name__ == "__main__":
    main()
