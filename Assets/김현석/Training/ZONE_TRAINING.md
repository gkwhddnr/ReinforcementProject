# 자기장 관측 v3 학습 실행

**처음부터 전체 학습을 다시 진행할 때는 [CURRICULUM_TRAINING.md](CURRICULUM_TRAINING.md)의 5개 전용 씬·설정·명령을 사용한다.** 이 문서의 기존 개별 실험과 실행 ID는 보존한다.

현재 Search는 중앙 깃발 점령 보조 학습으로 변경했다. **현재 실행 명령과 평가 절차는 [CAPTURE_TRAINING.md](CAPTURE_TRAINING.md)를 따른다.** 아래 `zone-v3-search-001` 명령과 90초/반경 0m 설정은 이전 실험의 재현 기록이다. 현재 Search는 180초/최종 반경 25m이며, 새 Run ID는 `zone-v3-search-capture-001`이다.

Unity 6000.3.28f1 / ML-Agents 4.2.0. Unity와 서버 Python 모두 이 변경본을 사용한다.
기존 v1(13입력)·v2(20입력) 모델과 보관본은 보존한다. v3는 21입력이므로 구형 체크포인트를 `--resume` 또는 `--initialize-from`으로 직접 불러오지 않는다. 기존 Combat은 아래 이식 절차로 21입력 체크포인트를 만든 뒤 Search부터 진행할 수 있다. Combat 재학습은 선택 사항이다.

## 준비된 씬

| 씬 | 용도 | 자기장 |
| --- | --- | --- |
| `OutdoorArenaLearning_Combat` | 41m 전투 기초, 처음부터 학습할 때 사용 | 꺼짐, 관측 13–20는 0 |
| `OutdoorArenaLearning_Search` | 기존 단계별 수색 스폰, 이식본 또는 Combat v3에서 이어 학습 | 켜짐 |
| `OutdoorArenaLearning_Final` | 원래 고정 배치에서 최종 확인 | 켜짐 |
| `OutdoorArenaLearning` | 기존 연결 검증 씬 | 꺼짐 |

씬은 이미 갱신되어 있으므로 일반 사용자는 재생성 메뉴를 실행할 필요가 없다. `ArenaMagneticZone` 컴포넌트 자체는 켜 두고 `Zone Enabled`로 게임 규칙을 제어한다.
Combat과 Search의 관측·행동 규격은 동일하다. 회전은 현재 설정의 90도/초를 유지한다.

## 관측 계약: duel-v3-21-5323-zone

기존 0–12는 유지한다. 행동은 기존 이산 분기 `[5,3,2,3]`이다.

| 인덱스 | 의미 | 정규화 |
| --- | --- | --- |
| 13 | 자기장 켜짐 | 0 또는 1 |
| 14–15 | 몸체 기준 자기장 중심의 상대 X/Z | 초기 반경으로 나누고 −1~1로 제한 |
| 16 | 현재 반경 | 초기 반경으로 나누고 0~1 |
| 17 | 현재 단계 목표 반경 | 초기 반경으로 나누고 0~1 |
| 18 | 현재 축소/대기 구간의 남은 시간 | 해당 구간 전체 시간으로 나누고 0~1 |
| 19 | 현재 축소 중 | 0 또는 1 |
| 20 | 현재 자기장 밖 | `ArenaMagneticZone.IsOutside()` 결과: 밖이면 1, 안·경계면 0 |

꺼져 있으면 13–20 전부 0이다. 모든 축소가 끝나면 남은 시간·축소 여부는 0이다.
자기장은 공개 환경 정보이며, 미탐지 적의 위치는 여전히 관측에 포함하지 않는다.

## 자기장과 보상

원본 Small 설정을 복사했다. 중심 (0,0,0), 초기 반경 110m, 최종 반경 0m다.
축소 완료 시간/반경은 15초/82.5m, 42초/55m, 67초/27.5m, 90초/0m다. 각각의 대기는 12초, 10초, 8초, 0초다. 시간은 시뮬레이션 시간이다. 구역 밖 피해는 1초마다 5이며 체력 100 기준 20회면 탈락한다.

학습 갱신 순서는 관측·행동 → 이동 → 사격 → 자기장 축소·피해 → 양쪽 생사 확인 → 종료 판정이다. 같은 스텝에 둘 다 죽으면 무승부다. 자기장은 학습 세션이 직접 갱신하며, 세션 대기·중단·평가 완료 후에는 독자적으로 진행하지 않는다. 리셋 시 반경·단계·피해 타이머를 초기화한다.

자기장 피해는 `damageReceivedWeight × 실제 자기장 피해 / 최대 체력`을 즉시 지급한다. 현재 설정이면 5 피해당 −0.02다. `enableBonuses=false`이면 부가 보상은 모두 꺼진다. 자기장 피해에 전투 피해 보너스를 중복 적용하지 않는다. 마지막 자기장 피해를 포함한 부가 보상을 먼저 전달하고, 종료 전이에는 승리 +1 / 패배 −1 / 무승부 0만 전달한다.

`rounds.jsonl`의 각 player에 `zoneDamageReceived`, `zonePenalty`, `outsideZoneSeconds`, `killedByZone`이 추가된다. 기존 `damageReceived`는 사격 피해다. `firstReward`/`secondReward`는 자기장 패널티도 합산한다. `manifest.json`의 `zoneJson`에 활성화·중심·단계·피해 설정을 기록한다. `arena-report`도 자기장 피해·체류 시간·사망 횟수를 별도로 집계한다.

## 기존 Combat 가중치 이식 → Search (현재 진행 경로)

`zone-v2-combat-001`의 100,103스텝 체크포인트를 `zone-v3-combat-transfer-001/DuelPPO/checkpoint.pt`로 이식해 두었다. 이 폴더는 Search 초기화 전용이며 평가용 ONNX는 없다. Git으로 이 폴더까지 받은 경우 아래 변환 명령은 생략한다.

이식은 정책망과 공유 가치망의 첫 층을 128×20에서 128×21로 늘리고 마지막 열을 0으로 둔다. 나머지 가중치·편향은 모두 보존한다. 같은 기존 20개 입력에 대해 첫 층 계산이 유지되므로 초기 정책은 기존 Combat과 같다. 자기장 밖 여부에 대한 반응은 이후 Search에서 학습한다. Adam 누적값과 스텝은 초기화하고 학습률 스케줄도 0스텝부터 시작한다. 자가대전 상대 풀·ELO는 새 실행에서 다시 시작한다.

서버 Docker의 Jupyter **터미널**에서 실행한다. PC와 서버 모두 v3 코드여야 한다.

```bash
cd /workspace/data4/khs/Github/ReinforcementProject
.venv/bin/python -m pip install --no-deps -e "Assets/김현석/Training/Python"

# 이식본 폴더를 Git으로 받지 않았을 때만 실행한다. 기존 출력 폴더는 덮어쓰지 않는다.
OMP_NUM_THREADS=1 .venv/bin/python -m reinforce_arena.migrate_zone \
  --checkpoint "Assets/김현석/PresentationArchives/Trainer/zone-v2-combat-001/DuelPPO/checkpoint.pt" \
  --output-run "Assets/김현석/PresentationArchives/Trainer/zone-v3-combat-transfer-001"

CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/duel-ppo-zone.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=zone-v3-search-001 --initialize-from=zone-v3-combat-transfer-001 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

PC에서 `OutdoorArenaLearning_Search`를 열고 `Use Python Policy=true`, `Training Run Id=zone-v3-search-001`, `Starting Search Tier=1`로 설정한다. 서버가 연결을 기다리면 일반 Play를 누른다. Candidate A/B는 평가용이므로 학습 때 지정할 필요가 없다. 기본 포트는 5004이며 기존 SSH 터널을 유지한다.

Search의 첫 실행에는 위 `--initialize-from`을 사용한다. 이후 중단 재개는 `--run-id=zone-v3-search-001 --resume`으로 바꾸고 `--initialize-from`은 제거한다. 이식본은 중단된 Search 실행이 아니므로 이식본에 `--resume`을 사용하지 않는다. 사용 중인 Run ID가 있다면 새 숫자로 구분하고 Unity의 Run ID도 맞춘다.

이식 도구는 20입력·FC128 2층·정규화/메모리 없음·공유 가치망·이산 분기 `[5,3,2,3]` 구조만 받는다. 다른 구조나 이미 21입력인 파일은 거부한다. `migration.json`에 원본 체크포인트 SHA-256·원본 스텝·규격·변환 내용을 기록한다. 원본 체크포인트는 수정하지 않는다.

## Jupyter 터미널: Combat부터 새 학습 (선택)

아래는 Docker 안의 Jupyter **터미널**에서 실행하는 Bash다. PC와 서버에 동일한 변경본을 반영하고 기존 5004 SSH 터널을 유지한다. 9292는 Jupyter 웹 접속 포트다.

```bash
cd /workspace/data4/khs/Github/ReinforcementProject
.venv/bin/python -m pip install --no-deps -e "Assets/김현석/Training/Python"
.venv/bin/python -c 'from reinforce_arena.trainer import SCHEMA; assert SCHEMA == "duel-v3-21-5323-zone"; print(SCHEMA)'

CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/duel-ppo-zone.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=zone-v3-combat-001 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

PC에서 `OutdoorArenaLearning_Combat`을 연다. Outdoor Arena의 `OutdoorArenaLearningSession`에서 `Use Python Policy`를 켜고 `Training Run Id`를 `zone-v3-combat-001`로 저장한다. 서버가 5004에서 대기하면 Play한다. 평가 메뉴는 학습 시작용이 아니다.

이번 단계 설정은 최대 100,000스텝, 요약 1,000스텝, 저장 5,000스텝, 보관 22개, 진영 교대 50,000스텝이다. 100,000스텝은 수렴 보장이 아니라 단계별 첫 예산이다. 실제 저장 번호는 경계에서 약간 달라질 수 있다. 모델 평가 후 다음 단계로 이동한다.

## 새 v3 Combat을 학습한 경우 Search로 이어 학습 (선택)

Combat의 v3 체크포인트를 확보한 뒤 Unity Play를 멈추고 Search 씬으로 바꾼다.

```bash
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/duel-ppo-zone.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=zone-v3-search-001 --initialize-from=zone-v3-combat-001 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

Unity `Training Run Id`도 `zone-v3-search-001`로 바꾼다. 새 단계는 0스텝부터 세며 Combat 가중치를 가져온다. 같은 단계의 중단 재개는 같은 Run ID에 `--resume`을 사용하고 `--initialize-from`은 뺀다. Search 재개 시 이전 로그의 `searchTier`를 `Starting Search Tier`에 맞춘다. 진급 판정 창은 새 실행에서 다시 쌓인다.

평가 메뉴에서 `Candidate A`가 비어 있으면 `Trainer/zone-v3-combat-<숫자>` 또는 `Trainer/zone-v3-search-<숫자>` 중 실행 번호가 가장 큰 폴더의 최종 `DuelPPO.onnx`를 자동 지정하고 씬에 저장한다. 최종 ONNX가 없는 폴더와 구형·smoke 실행은 건너뛴다. 최신 실행은 최고 성능 모델이라는 뜻은 아니다. 직접 지정한 Candidate A와 Opponent B도 반드시 v3의 21입력 모델을 사용한다. 이번 규격 변경에서 Combat 씬에 저장된 v2 Candidate A 참조는 비웠으며 모델 파일은 보존했다. 이후 직접 지정한 모델은 유지하며, B가 비어 있으면 A와 같은 모델을 쓴다. 새 실행을 자동 선택하려면 A를 비우고 저장한 뒤 평가 메뉴를 다시 누른다. 모델이 없으면 Play를 시작하지 않고 Console에 안내한다.

이미 사용한 Run ID에 `--force`를 붙이지 않는다. 다른 실험은 새 ID로 구분한다. 기존 13/20입력 ONNX 대신 새 21입력 ONNX를 Candidate A/Opponent B에 지정해 기존 평가 메뉴로 비교한다.

## 실행 검증 위치

개발 PC에서는 학습·추론·Unity 실행 검증을 하지 않는다. Unity 테스트와 실제 연결 검증은 검증용 다른 PC에서, 학습은 서버에서 실행한다. 수렴과 자기장 회피 개선은 자기장 피해량·밖에 머문 시간 및 고정 상대 평가로 판단한다.

## v3 변경 검증 (2026-12-04)

- 관측 20번 추가, Unity/Python 21입력 규격, v3 실행·평가 모델 선택을 함께 갱신했다.
- 안·경계·밖 판정이 피해 판정과 같고 센서의 마지막 값까지 전달되는 Unity 테스트를 추가했다. Unity 테스트는 이번에 실행하지 않았다.
- Python 소스에서 관측 검사 함수와 관련 테스트 2개만 분리 실행해 통과했다. 13/20입력 거부·21입력 허용, Unity/Python 규격 일치, Python 구문 및 `git diff --check`도 확인했다. 모델 생성·추론·ONNX 내보내기·학습과 Unity 컴파일/실행은 하지 않았다.
- 실제 v2 Combat 체크포인트 이식 검사 2개가 통과했다. 모든 기존 텐서 보존·추가 열 0·Adam 누적값/스텝 초기화·원본 SHA 보존·잘못된 규격과 덮어쓰기 거부를 확인했다. 학습·추론·역전파·ONNX 내보내기는 실행하지 않았다.
- 아래 v2 검증 결과는 과거 기록이며 v3 실행 검증 결과가 아니다.

## 과거 v2 검증 기록 (2026-12-04)

- Unity 6000.3.28f1: 학습 테스트 32/32 통과. 새 관측 정규화·잘못된 값 거부, 90초 축소 일정, 실제 Search 씬의 동시 자기장 사망·무승부·리셋·세션 정지 시 갱신 중단을 포함한다.
- Python pytest: 5/5 통과. 20입력 정책·가치망, 구형 13입력 거부, ONNX 내보내기, 관측 범위 검증을 포함한다.
- Search preflight: 양 팀 각 2경기 정상 종료, 정상 종료 전이의 보상은 −1/0/+1, 실제 이동·앉기 관측, 가중치 불변 확인. 종료 시 진행 중이던 다음 경기는 Aborted로 별도 기록되며 평가에서 제외된다.
- 실제 CPU PPO smoke: Combat 4,096스텝 목표 실행 후 `DuelPPO-4317.onnx` 저장, Search가 Combat `checkpoint.pt`에서 초기화하여 0스텝부터 학습한 뒤 `DuelPPO-4255.onnx` 저장. 정상 완료 경기 수는 Combat 3회, Search 9회다. 이는 연결 검증이며 성능 평가가 아니다.
- 두 ONNX의 입력 폭 20과 파일 형식 검사 통과. 기록의 승패·부가 보상·자기장 패널티 합산 및 Combat 자기장 피해 0 확인. Search 완료 경기의 자기장 피해 합계는 750이었다.
- 씬 4개의 자기장 참조·활성화 설정과 새 `.meta`, `git diff --check` 확인.
- 실행 로그와 테스트 XML은 로컬 `/tmp/reinforce-zone-validation`에 보관했다. Unity 배치 시작 중 Editor 검색 인덱스의 `SearchDatabase` 예외가 기록됐으나 위 학습·저장은 정상 완료됐다. 게임 학습 코드의 예외와는 구분한다.
- 원격 Docker/GPU 실행, 장기 수렴, Windows 플레이어 빌드는 이번에 실행하지 않았다.
