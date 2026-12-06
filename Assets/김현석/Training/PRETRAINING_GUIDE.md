# 1대1 자기대전: 학습 실행 전 연결 안내

**처음부터 전체 학습을 다시 진행할 때는 [CURRICULUM_TRAINING.md](CURRICULUM_TRAINING.md)의 5개 전용 씬·설정·명령을 사용한다.** 이 문서의 기존 개별 실험과 실행 ID는 보존한다.

현재 실행 명령·v2 호환성·자기장 보상은 [자기장 학습 안내](ZONE_TRAINING.md)를 따른다. 아래 초기 검증 기록은 당시 결과다.

2026-11-29 · 김현석 · Unity 6000.3.28f1 / com.unity.ml-agents 4.2.0

## 이번 구현의 범위

Python은 FC128 → ReLU → FC128 → ReLU 모델과 PPO/self-play 학습을 담당한다. 공식 PPO의 버퍼·손실·최적화·체크포인트·자기대전 구현을 사용하고, `arena_ppo` 플러그인이 정책과 가치 인코더의 은닉 활성화만 ReLU로 교체한다. 행동 출력과 가치 출력은 기존 형식을 보존한다.

Unity는 실제 게임의 물리·피해·관측·보상 판정·경기 관리를 담당한다. 같은 물리나 보상 계산을 Python에 중복 구현하지 않는다. Python preflight는 실제 모델로 행동을 생성하지만 역전파나 optimizer.step을 호출하지 않는다. 본 학습은 아직 실행하지 않는다.

## 파일과 실행 흐름

| 위치 | 역할 |
| --- | --- |
| `Integration/OutdoorArenaLearningSession.cs` | 단일 경기·고정 스텝·Academy 제어, 반복 경기, 기록 |
| `Integration/OutdoorArenaLearningBridge.cs` | 조원 상태 → 관측, 정책 행동 → 이동 입력 |
| `Training/Scripts/LearningSettings.cs` / `Data/OutdoorArenaLearning.asset` | 임시 수치와 부가 점수 설정 |
| `Training/Scripts/DuelMetrics.cs` | 실제 피해·생존·교전·엄폐 집계와 임시 점수 계산 |
| `Training/Scenes/OutdoorArenaLearning.unity` | OutdoorArenaSmall 기반 학습용 복사본 |
| `Training/Python/reinforce_arena/trainer.py` | ReLU PPO 트레이너 플러그인 |
| `Training/Python/reinforce_arena/preflight.py` | 실제 Unity 통신 검증, 가중치 불변 확인 |
| `Training/Python/reinforce_arena/report.py` | JSONL 결과를 핵심·보조 지표로 집계 |

물리 스텝 순서: Academy 관측·행동 → 양쪽 이동·회전 → 물리 위치 동기화 → 양쪽 사격·피해 → 자기장 축소·피해 → 사건 집계·양쪽 탈락 확인 → 경기 시간·결과 정산. 자체 FixedUpdate/Update와 학습 호출이 중복 실행되지 않도록 학습 모드에서 기존 자동 갱신을 중지한다. 관전 카메라는 이동 기준에 사용하지 않는다.

사격은 기존 순차 hitscan 판정이다. 동일 조건에서 한 플레이어에게 항상 선공 우선권이 생기지 않도록 경기별 호출 순서를 교대한다. 같은 스텝에 양쪽 탈락이 확정되면 무승부지만, 판정을 동시 발사 엔진으로 바꾼 것은 아니다.

## 관측과 행동: duel-v3-21-5323-zone

현재는 [CAPTURE_LESSON.md](CAPTURE_LESSON.md)의 전용 Capture 씬에서 깃발 도달을 먼저 학습한다. Search는 중앙 깃발 점령 보조 목표를 사용한다. 관측 규격은 그대로 유지하며, 깃발과 자기장 중심의 X/Z 일치를 검사한다. 보상·점령 반경·완화된 자기장·서버 실행·평가 절차는 [CAPTURE_TRAINING.md](CAPTURE_TRAINING.md)를 따른다.

| 관측 인덱스 | 값 |
| --- | --- |
| 0 | 체력 / 최대 체력 |
| 1 | 수평 속도 / 질주 기준 최대 속도 |
| 2–5 | 몸체 앞·오른쪽·뒤·왼쪽 엄폐 거리 / 센서 범위 |
| 6 | 오토에임 표적 유무 |
| 7–9 | 몸체 기준 표적 상대 위치 / 탐지 거리, -1~1 |
| 10 | 실제 앉기 상태 |
| 11 | 기존 무기의 발사 가능 상태 |
| 12 | 현재 동적 명중률 |
| 13 | 자기장 활성화 여부 |
| 14–15 | 몸체 기준 자기장 중심 상대 X/Z / 초기 반경, -1~1 |
| 16–17 | 현재·단계 목표 반경 / 초기 반경 |
| 18 | 현재 축소·대기 구간의 남은 시간 비율 |
| 19 | 축소 중 여부 |
| 20 | 자기장 밖 여부: 밖이면 1, 안·경계·자기장 비활성 시 0 |

표적 없음은 6–9를 0으로 만든다. 평가용 상대 전체 위치·체력은 모델에 전달하지 않는다. 필수 연결 누락이나 NaN/Infinity는 정상적인 미탐지로 위장하지 않고 경기를 중단한다. 엄폐 거리에는 기존 ArenaCoverQuery의 레이어·태그 분류를 재사용한다. 별도 센서를 조원에게 추가 요청하지 않는다.

행동은 `[5,3,2,3]`: 이동(정지·전·후·좌·우), 회전(유지·좌·우), 사격(해제·유지), 이동 모드(일반·질주·앉기). 질주와 앉기는 동시에 선택할 수 없다. 머리 위가 막혀 일어서지 못하는 등 실제 실행 결과는 관측 10번으로 확인한다. 수동 입력과 ArenaDuelBot은 학습 플레이어의 제어권을 갖지 않는다.

## 경기·난수·기록

- 경기 ID는 프로세스 세션 안에서 1부터 증가한다. 재실행·병렬 실행은 Run ID + Session ID + Episode ID로 구분한다.
- 고정 맵·A/B 리스폰을 사용한다. 최초 생성과 재사용 모두 같은 ID·시드를 전투원에게 전달하고 체력·자세·입력·무기·과거 사건을 초기화한다.
- 한쪽 탈락은 승패, 같은 스텝의 양쪽 탈락 또는 시뮬레이션 300초 종료는 무승부다. Python의 환경 reset이나 연결 중단은 Aborted로 구분한다.
- 승자는 종료 시점까지, 패자는 탈락 시점까지 생존시간을 기록한다. 승자를 임의로 300초 생존한 것으로 기록하지 않는다.
- 지형 시드는 없지만 정책·사격 난수는 남아 있다. 기본 실행 시드 42와 경기별 파생 사격 시드를 기록한다.
- Unity Editor는 `Assets/김현석/PresentationArchives/<단계 또는 LearningRuns>/<run>/<session>/`에 기록한다. 빌드는 `Application.persistentDataPath/LearningRuns/<run>/<session>/`를 사용한다. `--arena-results=<절대경로>`로 변경할 수 있다. 서버의 새 학습에도 같은 구조를 사용하려면 `--results-dir="Assets/김현석/PresentationArchives/Trainer"`를 지정한다.
- manifest.json에 맵·설정·스키마·시드·코드 버전을, rounds.jsonl에 승패·실제 점수·생존·교전·사격 사건을 기록한다. Aborted는 평가 분모에서 제외한다.
- ArenaSpawnManager의 R키, 전투원의 T/R키·자동 전투 갱신은 학습 제어 중 비활성이다. 원래 데모 모드는 유지한다.

## 임시값과 결정 방법

| 설정 | 시작값 | 조정·확정할 기준 |
| --- | --- | --- |
| 회전 각속도 | 90도/초 | 시뮬레이션 시간 기준 90도 회전에 1초 |
| 결정 주기 | Academy 5스텝 | fixedDeltaTime=0.02일 때 새 결정 간격 0.1초. 2/5/10스텝을 같은 예산·상대로 비교 |
| 반응 지연 | 0.2초 | 사용자가 확정. 새 표적 식별 후 첫 발사 대기, 매 발사 추가 지연이 아님 |
| 엄폐 거리 범위 | 10m | 실제 아레나 엄폐 간격과 관측 포화 비율로 검토 |
| 엄폐 검사·인정·교전 종료 | 0.1초 / 0.5초 / 2초 | 엄폐 진입·잠깐 스침·피킹 리플레이를 직접 라벨링해 비교 |
| gamma / time_horizon | 0.9995 / 512 | 300초 종료 보상의 지연을 고려한 초안. 결정 주기 변경 시 함께 재검토 |
| 본 학습 예산 | 100만 경험 스텝 | 최초 1만 연결 검증·10만 예비 학습 이후 본 학습. 개선 추세가 있으면 300만까지 검토 |
| 자기대전 스냅샷 | 2만 스텝 | 상대 변경으로 성능이 크게 흔들리면 저장·교체 주기를 늘려 비교 |

학습 예산은 경기 수나 Unity 프레임 수가 아니다. 자기대전에서는 학습 진영을 교대하고 최신·과거 스냅샷 상대를 사용한다. 자기대전 승률 50%만으로 성능을 판단하지 않고 별도 고정 체크포인트 상대와 진영별 결과로 비교한다.

## 임시 부가 보상 공식

아래는 기존 회의의 후보 수치를 바탕으로 사용자가 임시값 구현을 허용한 계산식이다. 회의 확정 공식으로 표기하지 않는다. 모든 항목은 설정에서 조정하고 enableBonuses로 끌 수 있다.

```
가한 피해 = +0.4 × clamp01(실제 가한 피해 / 상대 최대 체력)
받은 피해 = -0.4 × clamp01(실제 받은 피해 / 자기 최대 체력)
생존 = +0.1 × clamp01(생존시간 / 300)
무교전 = 교전 0건이면 -0.1, 아니면 0
첫 교전 = 교전이 있으면 +0.2 × clamp01(1 - 첫 교전 시각 / 300), 없으면 0
총 보상 = 승패(+1/-1/0) + 위 부가 점수 합
```

실제 피해만 사용하고 피해 점수는 각각 최대 체력 한 번 분량으로 제한한다. 생존 점수는 매 프레임 0.1을 더하지 않는다. 회복 기능·회복 점수와 명중률 점수는 활성화하지 않는다. 오토에임이 결정하는 명중률을 직접 보상하면 조준 대기만 늘릴 수 있으므로 진단 관측·지표로 둔다.

결정 방법: 먼저 승패 보상만 둔 대조 실행과 비교한다. 피해 보상으로 결과보다 피해 교환을 선호하는지, 생존 보상으로 대치가 늘어나는지, 첫 교전 점수로 무모하게 돌진하는지 확인해 항목별 가중치를 바꾼다. 여러 항목을 한꺼번에 조정하지 않는다.

기본 self-play의 Elo는 마지막 보상의 부호를 승패로 해석한다. 따라서 종료할 때 부가 점수를 학습에 전달하는 비종료 정산 전이를 한 번 보낸 뒤 마지막 전이에는 +1/-1/0만 보낸다. 이 정산 전이는 시뮬레이션 시간을 증가시키거나 전투 행동을 실행하지 않는다. JSON의 총 보상에는 양쪽을 합산해서 기록한다.

## 엄폐 활용 교전 비율

상대에게 실제 발사하거나 둘 사이에 실제 피해가 발생하면 교전을 시작한다. 상대 총구 → 자신의 기본 조준점에 대한 기존 읽기 전용 QueryShotLine을 호출해, 사거리 안의 첫 차단체가 등록된 엄폐물인지 확인한다. 0.5초 연속 차단이면 그 플레이어의 해당 교전 1건을 인정한다. 누락된 표본은 연속성을 끊는다. 마지막 사격·피해에서 2초가 지나거나 경기가 끝나면 교전을 닫는다.

`엄폐 인정 교전 수 / 유효 교전 수`로 집계한다. 교전 0건은 null(N/A)이며, 같은 교전에서 여러 번 숨어도 한 번이다. 아군·외곽 경계·사거리 밖·단순 시야 이탈은 엄폐로 세지 않는다. 기본 조준점의 차단 지표이며 전신 방호를 의미하지 않는다. 엄폐 비율 자체에는 보상을 지급하지 않는다.

## 설치와 검증

Python 3.10.12를 사용한다. 저장소 루트 기준:

```sh
UV_PYTHON_INSTALL_DIR="$PWD/.python-runtime" uv venv --python 3.10.12 .venv
uv pip install --python .venv/bin/python -r Assets/김현석/Training/Python/requirements-lock.txt
uv pip install --python .venv/bin/python --no-deps -e Assets/김현석/Training/Python
.venv/bin/python -m pytest Assets/김현석/Training/Python/tests -q --disable-warnings
```

Python 패키지는 Unity 패키지의 원본 커밋 `82ce4998f18bbe05eb3de834cace09fc6564ba8e`에 고정했다. 소스 버전은 `mlagents / mlagents-envs 1.2.0.dev0`이다. PyTorch 2.8.0과 설치한 의존성 버전은 lock 파일에 기록한다. 설치 결과·가상환경·캐시·실험 결과는 커밋하지 않는다.

Unity에서 `Tools > Reinforcement > Create or Open Learning Scene`으로 학습 씬을 연다. 현재 저장된 씬은 `usePythonPolicy=1`이므로 Python 연결을 사용하는 모드다. 수동 동작 확인은 Play 전에 Session의 Use Python Policy를 해제한다. Python 모드에서 트레이너 연결에 실패하면 경기를 시작하지 않는다. 서버의 Jupyter로 학습할 때는 PC의 SSH 터널을 열고, 서버에 `Listening on port 5004`가 표시되면 Play를 누른다. Play 전에 Session의 **Training Run Id**에 서버의 `--run-id` 값을 입력하면 양쪽 기록을 대조할 수 있다. Unity 명령줄의 `--arena-run-id`가 Inspector 값보다 우선하며, 둘 다 생략하면 기존처럼 시각 기반 ID를 사용한다. Inspector의 LearningSettings에서 임시값을 검토한다.

학습 씬은 OutdoorArenaLearning.asset의 회전 속도인 초당 90도를 사용한다. 새 LearningSettings 에셋을 만들 때의 기본값은 초당 15도다. 엄폐 감지 범위는 10m다.

Windows의 `Training/Python/Start-TrainingTest.cmd`는 `duel-ppo-smoke.yaml`의 4,096스텝 테스트를 실행한다. `.venv` 설치 후 학습 씬의 Python Policy를 활성화하고, 학습기가 연결을 기다릴 때 Unity Play를 누른다. 이 파일은 CUDA를 지정하므로 CUDA 환경이 필요하며, CPU 실행 시 `--torch-device=cpu`로 바꾼다. 테스트도 실제 가중치를 갱신하므로 학습 없는 preflight와 구분한다. Windows에서의 실제 실행은 아직 검증하지 않았다.

학습 씬은 `OutdoorArenaSmall`의 지형과 스폰 배치를 사용한다. 실행 기록에는 맵 ID `outdoor-arena-small`과 스폰 배치 ID `outdoor-small-fixed-ab-01`이 남는다. 원본 씬의 배치 변경을 학습에 반영할 때는 맵 버전과 학습 씬을 함께 검토한다. Play 중 원자료를 보려면 기존 `Attach OutdoorArena Telemetry` 메뉴를 사용할 수 있다.

학습 없는 실제 연결 검증(macOS; 프로젝트를 사용 중인 다른 Editor를 닫은 상태):

```sh
.venv/bin/arena-preflight \
  --env /Applications/Unity/Hub/Editor/6000.3.28f1/Unity.app \
  --project "$PWD" --rounds 2 --output /private/tmp/arena-preflight
```

관측 범위·숨은 표적 처리·행동 범위·실제 이동·앉기·양쪽 Team ID·반복 종료·마지막 승패 보상·가중치 불변을 검사한다. 이 명령은 모델을 갱신하지 않는다. 출력의 optimizer_updates=0, weights_unchanged=true를 확인한다. 무학습 모델의 교전 실패나 무승부는 학습 성능 결과가 아니다.

집계는 `.venv/bin/arena-report <rounds.jsonl 경로>`로 실행한다. 승률은 무승부를 분모에 포함하고 중단은 제외한다. 엄폐는 교전별 분자·분모를 합산하고, 피해·생존시간 평균과 무교전 비율·첫 교전 시간 중앙값을 함께 출력한다.

## 실제 학습 시작 시 사용할 명령 — 아직 실행하지 않음

```sh
.venv/bin/mlagents-learn Assets/김현석/Training/Data/duel-ppo.yaml \
  --run-id=duel-relu-s42 --seed=42 \
  --env=/Applications/Unity/Hub/Editor/6000.3.28f1/Unity.app --no-graphics \
  --env-args -projectPath "$PWD" \
  -executeMethod Reinforce.LearningIntegration.Editor.OutdoorArenaLearningEditor.OpenPythonEnvironment \
  --arena-python --arena-seed=42 --arena-run-id=duel-relu-s42
```

`--env-args`는 마지막 옵션으로 두며 그 뒤는 Unity에 전달된다. 위 명령은 실제 최적화를 시작하므로 preflight와 구분한다. 학습 시드와 arena-seed를 함께 변경한다. 새 관측·행동 스키마는 이전 10개/[5,3,2] 모델과 호환되지 않는다.

## 다른 담당자 코드의 변경 범위

- 이동: 학습 제어 플래그, 몸체 기준 입력·고정 스텝 회전/이동 진입점 추가. 일반 Update/FixedUpdate는 기존 경로 유지.
- 전투 통합: 외부 ID·틱·시각으로 실행하는 진입점과 학습 중 T/R키 비활성 추가. 실제 명중·피해 계산은 기존 ShootingWeapon 사용.
- 스폰: 학습 관리자의 경기 ID·시드를 받는 진입점 추가. 최초 생성·반복 스폰의 초기화를 일치시키고 학습 중 테스트 봇·R키 리셋을 차단.
- 사격 테스트: 테스트용 RecordingShotActor를 RuntimeSupport 테스트 어셈블리로 이동하고 GUID 보존. Test Runner가 준비한 임시 씬에서 Single 모드의 독립 테스트 씬을 생성하도록 변경. 기존 고정 명중률 검사에는 useDynamicAccuracy=false를 명시하고, 동적 명중률 검사는 별도 유지한다. 사용자 씬의 보관·복원은 Test Runner가 담당한다. 제품 사격 코드는 수정하지 않음.
- 조원 원본 OutdoorArena 씬과 통합 프리팹은 수정하지 않음. 새 연결 코드는 feature/learning의 PR에서 검토하고 develop에는 자동 병합하지 않음.

## 검증 결과

2026-11-29 검증 결과:

develop 병합 전 최신 원격 변경을 반영한 뒤 Unity 전체 검사 46/46, Python pytest 3/3을 다시 통과했다. 본 학습·테스트 YAML을 공식 설정 로더로 읽고, Windows 실행 파일이 4,096스텝 설정을 가리키는지 정적으로 확인했다. Windows 실행과 Python↔Unity preflight는 이번 병합 검사에서 재실행하지 않았다. 이번 Unity 검사 결과는 `/private/tmp/reinforce-merge-tests-20261129.xml`에 남겼다.

| 검사 | 결과 |
| --- | --- |
| Unity 6000.3.28f1 전체 EditMode 검사 | 46/46 통과. 실제 Play 진입 검사를 포함 |
| Python pytest | 3/3 통과. 정책·가치 은닉층 ReLU, 13/[5,3,2,3] 규격, 가중치 불변, 잘못된 관측·중복 집계 거부 |
| 미학습 ONNX 내보내기 | onnx.checker 통과, Relu 노드·discrete_actions 출력 확인. 테스트 임시 파일만 생성 |
| 기본 설정 실제 Python↔Unity | 2경기 반복 종료, 양쪽 Team ID, 관측·행동 규격, optimizer_updates=0·가중치 불변 확인 |
| 비영점 부가 보상 검증 | 검증 중에만 생존 가중치를 0.2로 설정. 두 무승부의 부가 점수 각 +0.1과 최종 승패 보상 0 분리 확인. 이후 기본 0.1로 복원 |
| 최종 기본 설정 재검증 | 3,002 decision batches, 정상 종료 2에이전트, 실제 이동·앉기 관측, 가중치 불변·optimizer_updates=0, 배치 Editor 자동 종료까지 정상 완료 |
| 실제 JSONL 집계 | 중단 경기 제외, 무교전의 엄폐·첫 교전 값 N/A 확인 |

추가된 Unity 검사는 실제 학습 씬의 몸체 회전·앉기·동시 탈락 무승부·고정 리스폰과 체력·자세 초기화, 15,000 고정 스텝의 정확한 300초 종료, 엄폐 연속 표본과 피해 집계, 부가 정산 중 중단 시 이전 경기 중복 완료 방지를 포함한다.

로컬 검증 자료:
- `/private/tmp/reinforce-all-learning-tests.xml`
- `/private/tmp/reinforce-python-unity-preflight/`
- `/private/tmp/reinforce-python-unity-bonus-preflight/`
- `/private/tmp/reinforce-python-unity-final-preflight/`
- `/private/tmp/reinforce-final-report.json`

미학습 모델의 검증 경기에서는 교전 없이 시간 초과가 발생했다. 이는 연결·반복 종료 검증 결과이며 학습 성능 결과가 아니다. 첫 본 학습에서는 무교전 비율과 첫 교전 시간을 확인하고, 필요하면 맵·이동 수치와 보상 가중치를 별도로 비교해야 한다. 부가 점수와 회전 설정은 여전히 임시값이다.

본 학습·수렴·성능 비교와 Standalone 플레이어 빌드는 실행하지 않았다. 검증용 모델에는 optimizer update를 수행하지 않았으며, 새 연결은 develop에 자동 병합하지 않는다.

배치 Editor 시작 로그에 UnityEditor.Search.SearchDatabase의 인덱스 예외가 남았다. 학습 세션이 아닌 Editor 검색 인덱서의 스택이며, 이후 RPC 연결·검증 결과 저장·자동 종료는 정상 완료됐다. 검색 인덱서 자체는 이번 변경에서 수정하지 않았다.
