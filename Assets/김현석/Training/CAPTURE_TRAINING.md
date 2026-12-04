# 중앙 깃발 점령 보조 학습

**처음부터 전체 학습을 다시 진행할 때는 [CURRICULUM_TRAINING.md](CURRICULUM_TRAINING.md)의 5개 전용 씬·설정·명령을 사용한다.** 이 문서의 기존 개별 실험과 실행 ID는 보존한다.

점령 범위는 **노란색 반경 10m 경계선**으로 표시한다. Game 뷰에서는 학습·평가 중 지형 표면을 따라 표시되며, 좌상단에서 반경/지름과 A의 깃발까지 거리·Inside/Outside를 확인할 수 있다. 플레이 전 Scene 뷰에서도 Gizmos를 켜면 경계가 보인다. 경계는 판정과 같은 반경 상수를 사용하고 Collider나 관측을 추가하지 않는다.

깃발 도달부터 학습하는 별도 `OutdoorArenaLearning_Capture` 씬을 추가했다. **현재 권장 순서는 [CAPTURE_LESSON.md](CAPTURE_LESSON.md)의 Capture 기초 학습·평가 → 이 문서의 점령 Search다.** 아래 명령은 Search를 직접 시작할 때의 기록이며, Capture에서 이어올 때는 새 실행 ID `zone-v3-search-capture-002`와 `--initialize-from=zone-v3-capture-001`을 사용한다.

현재 `OutdoorArenaLearning_Search`는 기존 `Center Flag`를 중심으로 수평 반경 10m를 점령지로 사용한다. 기존 깃발 Transform을 직접 참조하며 다른 담당자의 깃발·지형 코드는 수정하지 않는다.

## 규칙과 관측

- 점령지는 Search의 보조 목표다. 승패는 기존처럼 상대 탈락 또는 300초 종료로 정하며 점령 점수로 자동 승리하지 않는다.
- 살아 있는 플레이어만 점령한다. 둘 다 점령지 안에 있으면 경합으로 처리하고 양쪽 단독 점령 보상을 멈춘다. 최초 진입 보상은 경합 여부와 관계없이 각자 한 번만 받는다.
- 점령지 경계도 안으로 판정하고 높이는 무시한다. 기존 관측과 같은 수평 X/Z 기준이다.
- 깃발과 자기장 중심의 X/Z가 같아야 한다. 누락·다른 씬 참조·비활성 깃발·중심 불일치·꺼진 자기장이면 시작을 중단한다.
- 입력은 그대로 `duel-v3-21-5323-zone`, 행동은 `[5,3,2,3]`이다. 14–15번의 자기장 중심 상대 위치가 깃발 방향이기도 하므로 입력을 추가하거나 기존 값을 재해석하지 않는다. 반경 10m는 고정 규칙이다. 미탐지 적의 위치를 관측에 추가하지 않는다.

## 보상

| 항목 | 규칙 | 경기당 플레이어별 상한 |
| --- | --- | --- |
| 접근 진척 | 시작 시 점령지 경계까지의 거리 중 새롭게 줄인 비율. 이전 최단 거리보다 가까워졌을 때만 지급 | +0.10 |
| 최초 진입 | 점령지에 처음 들어올 때 한 번 지급 | +0.10 |
| 단독 점령 | 혼자 안에 있는 동안 시뮬레이션 1초당 +0.01 | +0.20 |

점령 관련 총보상은 최대 +0.40이다. 왕복·재진입·장시간 머무르기로 상한을 초과할 수 없다. 경기마다 상태를 초기화한다. `enableBonuses=false`이면 접근·진입·점령 보상도 지급하지 않지만 지표는 기록한다. 자기장·사격·발견 보상과 최종 승패 보상은 별도로 유지한다. 점령 보상도 종료 전 전이에 전달하며 자가대전의 마지막 승패 신호에는 합치지 않는다.

## 자기장과 진급

Search만 초기 반경 110m → 최종 반경 25m로 변경했다. 30초 축소 4회, 중간 대기 각 20초이며 마지막 대기는 없다. 축소 완료 시점과 반경은 30초/88.75m, 80초/67.5m, 130초/46.25m, 180초/25m다. 최종 반경에서 깃발 점령지를 남겨 300초 경기 제한까지 교전할 시간을 확보한다. 밖의 피해는 기존 1초당 5다.

스폰 난도는 기존 Tier 1부터 시작한다. 최근 10경기에서 A의 발견 7회·사격 5회에 더해 깃발 진입 7회를 만족해야 다음 Tier로 진급한다. 점령 보상의 자동 감쇠나 자기장 난도의 자동 강화는 이번 단계에 넣지 않았다. 먼저 도달과 교전 지표를 검증하고 이후 단계를 정한다. Combat·Final 씬의 자기장 설정은 유지한다.

## 서버 Docker의 Jupyter 터미널

서버와 Unity PC 모두 같은 변경본을 반영한다. 입력 크기가 같으므로 기존 21입력 가중치를 그대로 초기값으로 사용할 수 있다. 이번 실행은 보존해 둔 Combat 이식본을 사용한다. 새 Run ID로 시작하므로 기존 Search 결과는 보존된다.

```bash
cd /workspace/data4/khs/Github/ReinforcementProject
.venv/bin/python -m pip install --no-deps -e "Assets/김현석/Training/Python"

CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/duel-ppo-zone.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=zone-v3-search-capture-001 \
  --initialize-from=zone-v3-combat-transfer-001 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

PC는 `OutdoorArenaLearning_Search`에서 `Use Capture Point=true`, `Capture Flag=Center Flag`, `Use Python Policy=true`, `Starting Search Tier=1`, `Training Run Id=zone-v3-search-capture-001`이 저장되어 있다. 기존 5004 SSH 터널을 유지하고 서버가 기다리면 일반 Play한다. 학습 실행은 서버에서만 진행한다. 처음부터 다시 Combat을 학습하거나 가중치를 재이식할 필요는 없다.

중단 후 재개는 같은 Run ID에 `--resume`을 붙이고 `--initialize-from`은 제거한다. 마지막 `searchTier`를 PC의 `Starting Search Tier`에 맞춘다. 진급 판단 창은 새 세션에서 다시 쌓인다.

최대 100,000스텝·5,000스텝 저장·22개 보관은 기존 설정이다. 100,000스텝은 수렴 보장치가 아니다. 5,000·10,000스텝 모델부터 깃발 도달·명중과 자기장 피해를 점검한다.

## 다른 PC에서 평가

학습 결과의 `zone-v3-search-capture-001` 폴더를 평가 PC의 같은 Trainer 위치로 옮긴다. `Candidate A`와 `Opponent B`를 비우고 씬을 저장한 뒤 `Tools → Reinforcement → Evaluate Search A vs B (20 rounds)`를 실행한다. 점령지가 켜진 씬에서는 `zone-v3-search-capture-<숫자>/DuelPPO.onnx` 중 가장 큰 실행 번호를 자동 선택한다. 기존 `zone-v3-search-001`은 자동 선택하지 않는다. 직접 지정한 A/B는 유지하므로 비교할 모델을 수동 지정할 수 있다.

기존과 같은 보류 스폰 10쌍을 양 진영에서 총 20경기 평가한다. `Starting Search Tier`는 평가 배치에 영향을 주지 않는다. GUI와 `evaluation.txt`의 `Flag`는 A가 점령지 안에 들어온 경기 수다. 이미 점령지 안에서 시작한 경우도 포함되므로 로그의 시작 조건을 함께 확인한다.

- `manifest.json`: `rewardMode=search-flag-capture-v1`, `capturePointJson`에 중심·반경·보상 상한, `zoneJson`에 변경된 축소 설정을 기록한다.
- `rounds.jsonl`: `captureEnabled`, `capturedRounds`, 각 player의 `capture`에 `startedInside`, `firstEntrySeconds`, `insideSeconds`, `soloSeconds`, `contestedSeconds`, 보상 상세와 합계를 기록한다. `firstReward`/`secondReward`에 점령 보상도 포함한다.
- `arena-report`: 점령 활성 경기만 분모로 도달률·시작부터 안에 있던 경기 수·평균 체류/단독/경합 시간·점령 보상·최초 진입 시간 중앙값을 집계한다. 구형 기록에는 점령 지표를 N/A로 표시한다.

깃발 도달만으로 성공이라고 판단하지 않는다. 실제 명중·전투 피해·자기장 피해도 함께 비교한다. 기존 001 평가와는 자기장과 보상이 달라졌으므로, 이전 모델과 새 모델을 비교할 때는 둘 다 이 점령 평가 환경에서 실행한다. 모델·시드·스폰·점령/자기장 설정을 맞춘다.

## 이번 검증 범위

- 실제 C# 점령 로직과 NUnit 테스트 소스를 독립 .NET 프로세스로 컴파일·실행해 5/5 통과했다. 상한·왕복·재진입·경합·탈락자·보상 비활성·리셋·시작부터 안에 있는 경우·잘못된 입력 거부를 포함한다.
- Python 점령 집계 테스트 1/1 통과. 중단 경기 제외, 구형 기록 호환, 도달률 분모와 시작 위치 구분을 확인했다.
- 변경한 C# 연동·Editor·기존 테스트의 구문 검사, Python 구문, 실제 깃발 Transform의 월드 X/Z와 참조, 자기장 일정·최종 반경, `git diff --check`를 확인했다.

로컬 학습·정책 추론·역전파·Unity Editor/Play 실행은 하지 않았다. Unity에서의 전체 컴파일·실제 깃발 주변 이동 가능 여부·서버 연결·학습 효과는 검증 PC와 서버에서 확인해야 한다.
