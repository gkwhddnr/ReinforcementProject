from copy import deepcopy

import pytest

from reinforce_arena.report import summarize


def test_capture_metrics_exclude_aborts_and_legacy_rounds_from_capture_denominator():
    player = dict(actorId=1, survivalSeconds=30, damageDealt=0, damageReceived=0,
                  engagements=0, coverEngagements=0, firstEngagementSeconds=-1,
                  capture=dict(firstEntrySeconds=5, insideSeconds=20, contestedSeconds=8,
                               soloSeconds=12, reward=0.32))
    round_ = dict(runId="capture", sessionId="one", episodeId=1, outcome="Draw",
                  captureEnabled=True, players=[player])
    missed = deepcopy(round_)
    missed["episodeId"] = 2
    missed["players"][0]["capture"] = dict(firstEntrySeconds=-1, insideSeconds=0,
                                          contestedSeconds=0, soloSeconds=0, reward=0.05)
    legacy = deepcopy(round_)
    legacy["episodeId"] = 3
    legacy.pop("captureEnabled")
    legacy["players"][0].pop("capture")
    aborted = dict(round_, episodeId=4, outcome="Aborted")
    result = summarize([round_, missed, legacy, aborted])
    row = result["by_actor"]["1"]
    assert result["aborted_rounds"] == 1
    assert row["rounds"] == 3
    assert row["capture_rounds"] == 2
    assert row["capture_arrivals"] == 1
    assert row["capture_started_inside_rounds"] == 0
    assert row["capture_arrival_rate"] == 0.5
    assert row["mean_capture_reward"] == pytest.approx(0.185)
    assert row["mean_capture_inside"] == 10
    assert row["mean_capture_solo"] == 6
    assert row["mean_capture_contested"] == 4
    assert row["median_first_capture_seconds"] == 5
    assert summarize([legacy])["by_actor"]["1"]["capture_arrival_rate"] is None
    round_["players"][0]["capture"]["startedInside"] = True
    assert summarize([round_])["by_actor"]["1"]["capture_started_inside_rounds"] == 1


def test_navigation_success_is_separate_from_search_capture_arrivals():
    player = dict(actorId=1, survivalSeconds=8, damageDealt=0, damageReceived=0,
                  engagements=0, coverEngagements=0, firstEngagementSeconds=-1)
    success = dict(runId="lesson", sessionId="one", episodeId=1, outcome="FirstWins",
                   captureOnly=True, captureSuccess=True, players=[player])
    failure = dict(success, episodeId=2, outcome="SecondWins", captureSuccess=False)
    search = dict(success, episodeId=3, captureOnly=False)
    row = summarize([success, failure, search])["by_actor"]["1"]
    assert row["rounds"] == 3
    assert row["capture_lesson_rounds"] == 2
    assert row["capture_lesson_successes"] == 1
    assert row["capture_lesson_success_rate"] == 0.5


def test_search_v2_report_excludes_spawn_inside_and_keeps_legacy_counts():
    player = dict(actorId=1, survivalSeconds=10, damageDealt=0, damageReceived=0,
                  engagements=0, coverEngagements=0, firstEngagementSeconds=-1,
                  capture=dict(firstEntrySeconds=0.02, startedInside=True, insideSeconds=10,
                               contestedSeconds=0, soloSeconds=10, reward=0.1))
    record = dict(runId="search", sessionId="one", episodeId=1, outcome="Draw",
                  captureEnabled=True, searchCenterProgress=True, players=[player])
    row = summarize([record])["by_actor"]["1"]
    assert row["capture_arrivals"] == 0
    assert row["median_first_capture_seconds"] is None
    record["players"][0]["capture"]["startedInside"] = False
    assert summarize([record])["by_actor"]["1"]["capture_arrivals"] == 1
    record["players"][0]["capture"]["startedInside"] = True
    record.pop("searchCenterProgress")
    assert summarize([record])["by_actor"]["1"]["capture_arrivals"] == 1
