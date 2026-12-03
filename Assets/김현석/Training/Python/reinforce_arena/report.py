"""Aggregate completed rounds; aborted rounds never enter evaluation denominators."""
import argparse
import json
from pathlib import Path


def summarize(rounds):
    seen = set()
    rows = {}
    aborted = 0
    for record in rounds:
        key = (record["runId"], record["sessionId"], record["episodeId"])
        if key in seen:
            raise ValueError(f"Duplicate round: {key}")
        seen.add(key)
        if record["outcome"] == "Aborted":
            aborted += 1
            continue
        if record["outcome"] not in {"FirstWins", "SecondWins", "Draw"}:
            raise ValueError("Unknown completed outcome")
        for index, player in enumerate(record["players"]):
            row = rows.setdefault(str(player["actorId"]), dict(rounds=0, wins=0, draws=0,
                survival_sum=0.0, damage_dealt_sum=0.0, damage_received_sum=0.0,
                zone_damage_sum=0.0, outside_zone_sum=0.0, zone_deaths=0,
                engagements=0, cover_engagements=0, no_engagement_rounds=0, first_times=[]))
            row["rounds"] += 1
            row["wins"] += record["outcome"] == ("FirstWins" if index == 0 else "SecondWins")
            row["draws"] += record["outcome"] == "Draw"
            row["survival_sum"] += player["survivalSeconds"]
            row["damage_dealt_sum"] += player["damageDealt"]
            row["damage_received_sum"] += player["damageReceived"]
            row["zone_damage_sum"] += player.get("zoneDamageReceived", 0)
            row["outside_zone_sum"] += player.get("outsideZoneSeconds", 0)
            row["zone_deaths"] += bool(player.get("killedByZone", False))
            row["engagements"] += player["engagements"]
            row["cover_engagements"] += player["coverEngagements"]
            row["no_engagement_rounds"] += player["engagements"] == 0
            if player["firstEngagementSeconds"] >= 0:
                row["first_times"].append(player["firstEngagementSeconds"])
    import statistics
    for row in rows.values():
        n = row["rounds"]
        row["win_rate"] = row["wins"] / n
        row["mean_survival_seconds"] = row.pop("survival_sum") / n
        row["mean_damage_dealt"] = row.pop("damage_dealt_sum") / n
        row["mean_damage_received"] = row.pop("damage_received_sum") / n
        row["mean_zone_damage_received"] = row.pop("zone_damage_sum") / n
        row["mean_outside_zone_seconds"] = row.pop("outside_zone_sum") / n
        row["cover_engagement_ratio"] = row["cover_engagements"] / row["engagements"] if row["engagements"] else None
        row["no_engagement_rate"] = row["no_engagement_rounds"] / n
        times = row.pop("first_times")
        row["median_first_engagement_seconds"] = statistics.median(times) if times else None
    return {"aborted_rounds": aborted, "by_actor": rows}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("records", type=Path, nargs="+")
    args = parser.parse_args()
    rounds = [json.loads(line) for path in args.records for line in path.read_text().splitlines() if line.strip()]
    print(json.dumps(summarize(rounds), indent=2))


if __name__ == "__main__":
    main()
