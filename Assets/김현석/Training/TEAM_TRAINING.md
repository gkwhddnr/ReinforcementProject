# 3대3 상위 MA-POCA 단계별 학습

Unity **6000.3.28f1**, ML-Agents **4.2.0**, Python ML-Agents **1.2.0.dev0** 기준이다. 아래 학습 명령은 **서버 Docker의 Jupyter 터미널**에서 실행한다. Unity는 기존처럼 다른 PC에서 실행할 수 있다.

## 구성

- 각 학습 씬은 **4×4 경기장 16개**, 경기장마다 **A팀 3명 + B팀 3명**이다. 16개 경기장은 편집 상태에 배치되어 있고, **총 96명은 Play 시 생성**된다.
- 경기장 간격은 512m다. 물리 월드는 공유하지만 상대 목록은 자기 경기장 3명으로 제한한다. Actor ID는 96명 모두 다르고, NavMesh 경로가 자기 지형 범위 안인지 검사한다. 자기장·보상·경기 시간·리셋은 경기장별로 독립적이다.
- 팀 그룹은 총 32개다. 상위 Behavior는 `SquadTactics`, Behavior의 Team ID는 모든 경기장에서 A=0/B=1이다. 사격용 ShotActor 팀 ID는 경기장마다 구분한다. 전체 월드의 Academy를 경기장 수만큼 중복 호출하지 않는다.
- 하위는 `PresentationArchives/Trainer/curriculum-v3-zone-001/DuelPPO.onnx`를 **InferenceOnly로 고정**한다. 기존 관측 21개와 행동 `[5,3,2,3]`을 유지한다. 기존 PPO 가중치를 상위에 이식하지 않는다.
- 상위는 관측 65개·행동 `[5]`를 별도로 학습한다. `arena_poca`는 Unity MA-POCA에 ReLU·입력 규격 검사를 추가한 트레이너다. 2단계부터는 앞 단계의 **상위 MA-POCA 체크포인트**를 이어받는다.
- 목적지 이동은 NavMesh 경로와 기존 CharacterController 입력을 사용하는 **규칙 기반 제어**다. 이동 중 발사는 막고, 도착 또는 자율 전투 명령에서 고정 PPO로 제어권을 돌려준다. 이 이동을 강화학습으로 배웠다고 설명하지 않는다. 사다리/off-mesh 이동은 지원하지 않아 전용 경기장에서 링크를 제거했다.
- 기본적으로 15개 경기장의 렌더링을 숨기고 경기장 1개만 카메라에 비춘다. 숨긴 경기장도 학습한다. `Hide Other Arena Visuals`로 바꿀 수 있다. 같은 고정 PPO의 CPU Burst 추론은 ML-Agents가 배치 처리한다.
- 16개가 16배 속도를 보장하지는 않는다. Unity 물리·시야 검사·고정 PPO 추론은 Unity 실행 머신의 CPU를 사용한다.

기존 1대1 씬·설정과 원본 지형·NavMesh·전투 프리팹은 보존한다. 전용 `TeamArena.prefab`과 데모 HUD·입력을 끈 `TeamCombatant.prefab`을 추가했다.

**회전은 기존 검증과 같은 90도/초**다. `OutdoorArenaLearning.asset` 값이며 코드 기본값 15도와 다르다. 15도로 바꿀 때는 별도 실험으로 구분하고 하위 전투를 다시 평가한다.

## PC 준비

1. 서버와 PC에서 같은 변경본을 사용한다. 검증된 Zone 001 ONNX도 PC에 있어야 한다. 생성된 씬에는 이미 지정되어 있다.
2. `Assets/김현석/Training/Scenes/Team_01_Combat_16.unity`를 연다. Hierarchy의 `Team Training World` 아래에 `Arena 01`~`Arena 16`이 있다.
3. World Inspector의 `Worker Model`, `Worker Settings`, `Arenas` 16개 참조를 확인한다. 학습 씬의 `Evaluation`은 꺼져 있다.
4. 기존 서버↔PC **5004 연결/SSH 터널**을 유지한다. Jupyter 웹 9292와 학습 통신 5004는 별개다. 경기장 16개 때문에 포트를 16개 열 필요는 없다.
5. 서버 트레이너에 `Listening on port 5004`가 뜨면 PC에서 일반 Play를 누른다. 트레이너가 없으면 휴리스틱으로 조용히 학습을 대신하지 않고 중단한다.
6. 정상 시작 로그는 `Team tactics ready: 16 arenas, 96 characters, 3v3, stage ...`다. 1명 사망으로 경기가 끝나지 않고 각 경기장이 독립적으로 재시작하는지 확인한다.

씬은 이미 저장되어 있다. 재생성이 필요할 때만 `Tools > Reinforcement > Team > Create 16-arena scenes`를 사용한다. 이 메뉴는 전용 씬/프리팹을 덮어쓰므로 Inspector 수정은 먼저 보존한다. `Validate scenes and spawn paths (no Play)`는 정책 실행 없이 참조·스폰·경로를 검사한다.

## 서버 공통 준비

```bash
cd /workspace/data4/khs/Github/ReinforcementProject
git pull
.venv/bin/python -m pip install --no-deps -e "Assets/김현석/Training/Python"
trainer_dir="Assets/김현석/PresentationArchives/Trainer"
```

**Unity 환경 1개 안에 경기장 16개**이므로 `--num-envs=1`을 유지한다. 16으로 바꾸는 것은 환경 프로세스를 추가하는 다른 설정이다.

각 씬의 `Training Run Id`는 아래 명령과 같다. 실행 ID를 바꾸면 PC Inspector와 다음 단계의 `--initialize-from`도 맞춘다. 기존 결과가 있으면 새 ID를 사용한다. 같은 실험 재개에만 `--resume`을 붙인다. `--force`는 기존 결과를 덮어쓰므로 기본 명령에서 제외했다.

## 0. 서버 연결 확인

PC: **Team_01_Combat_16**. `Training Run Id`를 잠시 `team-v1-smoke-001`로 맞춘다.

```bash
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/team-smoke.yaml" \
  --results-dir="$trainer_dir" --run-id=team-v1-smoke-001 \
  --num-envs=1 --base-port=5004 --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

4,096 상위 스텝에서 끝나는 연결 확인이다. 다음 항목을 확인하고 본 학습으로 넘어간다.

- `SquadTactics`의 관측 65·행동 `[5]` 형상 오류 없음.
- 경기장 16개가 각각 3대3이고, 사망자는 즉시 부활하지 않음.
- 전멸·300초 종료 후 해당 경기장만 재시작하고 다시 팀당 3명으로 등록됨.
- `SquadTactics.onnx`·`.pt` 저장. 하위 `FrozenZoneWorker`를 학습하는 trainer는 없음.
- Unity Console의 경로·경기장 소유권·관측 예외, Python 통신 오류 없음.

성능 평가가 아니다. 끝나면 Unity를 멈추고 Run ID를 본 학습용으로 돌린다. 본 학습은 smoke 가중치를 이어받지 않는다.

## 단계와 예산

| 단계 | PC 씬 | 목적 | 초기 예산 |
| --- | --- | --- | --- |
| 1 Combat | `Team_01_Combat_16` | 근거리 전투·지원 선택, 팀 보상 연결 | 100,000 |
| 2 Tactics | `Team_02_Tactics_16` | 실전 거리에서 중앙 집결·아군 지원·교전 전환 판단 | 100,000 |
| 3 Zone | `Team_03_Zone_16` | 기본·경계 배치에서 후퇴와 교전 전환 판단 | 100,000 |
| 4 SelfPlay | `Team_04_SelfPlay_16` | 최근·과거 상대 정책과 자가대전 | 500,000 |

1~3단계의 B팀은 같은 Zone 하위 모델과 고정된 규칙 상위를 쓴다. Combat에서는 자율 전투, 이후에는 미발견 시 집결·적 발견 시 자율 전투·자기장 밖에서 후퇴다. 4단계는 양 팀 상위를 자가대전으로 연결한다.

Combat은 깃발 양쪽 약 7.5m 팀 중심에서 시작한다. 평가는 약 8.5m와 다른 각도를 사용한다. 멤버 위치는 이격·충돌·NavMesh를 검사하므로 각 캐릭터의 정확한 거리는 다르다. 2~4단계는 기존 맵의 훈련 16쌍과 보류 평가 10쌍을 분리한다. Tactics 003은 중간 거리와 실전 거리를 혼합한다. Zone/SelfPlay의 훈련 스폰은 기존 거리에서 시작하며, Zone 002는 일부 경기에서 자기장 시작 반경을 줄인다.

예산은 수렴 보장이 아니다. 스텝은 **상위 에이전트별 결정 수의 합계**이며 게임 시간·에피소드·기존 개인 PPO 스텝과 구분한다. 상위 결정은 시뮬레이션 0.5초마다, 1~3단계 학습 측 상위 에이전트는 48명이다. 각 단계 완료 후 평가를 통과해야 다음 단계로 간다.

## 1. Combat 처음 시작

PC: **Team_01_Combat_16**, `Training Run Id=team-v1-combat-001`.

```bash
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/team-combat.yaml" \
  --results-dir="$trainer_dir" --run-id=team-v1-combat-001 \
  --num-envs=1 --base-port=5004 --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

1대1 PPO의 `.pt`나 `--initialize-from`은 지정하지 않는다. 하위 ONNX는 Unity가 사용한다. 끝나면 Lesson=Combat으로 아래 100경기 평가를 수행한다.

## 2. 집결·지원 판단

PC는 **Team_02_Tactics_16**을 열고 `Training Run Id=team-v1-tactics-003`, `Lesson=Tactics`, `Evaluation=꺼짐`, `Seed=42`로 맞춘다. 경기장 16개에서 3대3 경기가 하나의 Unity 인스턴스 안에서 병렬로 진행된다. 하위 Worker Model에는 기존 Zone 001의 `DuelPPO.onnx`를 사용한다.

Tactics 002의 124,852스텝이 규칙 상대에게 50승 50패를 기록했다. Tactics 003은 이 상위 체크포인트에서 이어 학습한다. 집결과 지원 이동 중 **살아 있는 적을 직접 탐지하면 다음 물리 틱에 자율 전투로 전환**한다. 진행 중이던 지원 명령은 이때 해제하고 다음 상위 결정에서 새 명령을 선택한다. 경기 로그의 `supportCombatTransitions`에 자동 전환 횟수를 팀별로 기록한다.

첫 경기부터 16개 중 **12개는 기존 거리(100%)**, **4개는 중간 거리(78%)**로 시작한다. 경기장별 진행에 따라 혼합 배치를 순환하고, 같은 배치가 양 진영에 적용된 뒤 중간 거리로 선택할 배치를 바꾼다. 실제 스폰은 NavMesh 투영과 충돌 검사 후 정한다. 보상과 관측·행동 스키마는 002와 같다. 우선 **10만 상위 스텝**을 학습하고 **1만 스텝마다** 체크포인트를 저장한다.

서버 주피터 터미널에서 아래 블록을 실행한다. 124,852스텝 `.pt`를 별도 초기화 폴더에 준비하고, 복사본이 원본과 일치할 때 학습을 시작한다.

```bash
cd /workspace/data4/khs/Github/ReinforcementProject
trainer_dir="Assets/김현석/PresentationArchives/Trainer"
init_run="team-v1-tactics-002-selected-124852"
source_pt="$trainer_dir/team-v1-tactics-002/SquadTactics/SquadTactics-124852.pt"
init_dir="$trainer_dir/$init_run/SquadTactics"

if test -s "$source_pt" && mkdir -p "$init_dir" &&
   { test -e "$init_dir/checkpoint.pt" || cp "$source_pt" "$init_dir/checkpoint.pt"; } &&
   cmp -s "$source_pt" "$init_dir/checkpoint.pt"; then
  CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
    "Assets/김현석/Training/Data/team-tactics.yaml" \
    --results-dir="$trainer_dir" --run-id=team-v1-tactics-003 \
    --initialize-from="$init_run" \
    --num-envs=1 --base-port=5004 --seed=42 --torch-device=cuda:0 --timeout-wait=300
else
  printf '%s\n' 'Check the 124852 source checkpoint and the initialization copy.' >&2
fi
```

Lesson=Tactics로 003 코드에서 Rule 기준팀, 002의 124,852 모델, 003 학습팀을 같은 조건에서 각각 평가한다. 보류 평가에는 기존 거리(100%)를 사용한다. Rule과 002 모델을 같은 003 코드에서 평가하면 실행 규칙 변경의 효과와 추가 학습의 효과를 구분할 수 있다. 깃발은 집결 목표이며 승리 조건은 전멸 또는 제한 시간 판정이다.

## 3. 자기장 대응

PC는 **Team_03_Zone_16**을 열고 `Training Run Id=team-v1-zone-003`, `Lesson=Zone`, `Evaluation=꺼짐`, `Seed=42`로 맞춘다. Worker Model은 기존 1대1 Zone 001의 `DuelPPO.onnx`를 사용한다.

Zone 002는 기본 평가에서 Tactics 003의 52승보다 높은 58승을 기록했다. 경계 압박에서는 두 모델 모두 63승이었고 팀의 경기당 자기장 피해는 2.4 HP에서 3.1 HP로 늘었다. Zone 002 훈련 415경기 중 학습팀이 자기장 피해를 받은 경기는 18경기였다. 피해 틱 전에 링 밖에 머문 시간은 보상에 반영되지 않았다.

Zone 003은 **Zone 002 최종 체크포인트**에서 시작한다. 기존 교전 전환과 후퇴 규칙을 유지한다. 첫 경기부터 16개 경기장을 **기본 8개, 경계 안쪽 시작 4개, 경계 밖 시작 4개**로 운영하고 유형을 배치별로 순환한다. 경계 안쪽 시작은 기존 압박과 같다. 경계 밖 시작에서는 학습팀에 더 바깥쪽 스폰 묶음을 배정하고, 가장 바깥에 있는 팀원이 경계에서 3~4m 밖에 있도록 자기장 일정만 미리 진행한다. 두 압박 유형 모두 경기 타이머와 피해는 스폰 배치 후 시작한다.

Zone 003 학습에서는 살아 있는 팀원 1명이 경계 밖에 1초 머무르면 팀 보상 **0.01**을 차감한다. 팀별 차감은 경기당 **0.15**까지며, 기존 승패·전투 피해·자기장 피해 보상과 별도로 누적한다. 로그의 `zoneStartMode`, `zoneStartRadius`, `outsideSeconds`, `zoneExposurePenalty`로 노출과 차감을 확인한다.

```bash
cd /workspace/data4/khs/Github/ReinforcementProject
trainer_dir="Assets/김현석/PresentationArchives/Trainer"

CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/team-zone.yaml" \
  --results-dir="$trainer_dir" --run-id=team-v1-zone-003 \
  --initialize-from=team-v1-zone-002 \
  --num-envs=1 --base-port=5004 --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

초기 예산은 10만 상위 스텝, 저장 주기는 1만 스텝, 초기 학습률은 0.0001이다.

**Zone 평가 조건은 Zone 002와 같다.** `Team_00_Evaluation`의 `Lesson=Zone`에서 `Zone Pressure Evaluation`을 끄면 기본 일정이고, 켜면 경계 안쪽에서 시작한다. 경계 밖 시작과 체류 감점은 Zone 학습에만 적용한다. 비교에는 옵션 값과 Seed가 같은 Rule 기준팀, Tactics 003, Zone 002 기록을 사용한다. 기본 일정의 승패·실제 피해로 교전 성능을, 경계 압박 일정의 자기장 밖 시간·피해·사망으로 회피 성능을 확인한다.

## 4. 자가대전

PC는 **Team_04_SelfPlay_16**, `Training Run Id=team-v1-selfplay-001`을 사용한다. 기본 경기에서 자기장 피해가 드물고 교전 성능이 우선이면 기본 평가를 통과한 Zone 002에서 시작한다. Zone 003을 학습한 뒤 같은 평가에서 교전을 유지하고 경계 압박 대응이 개선됐음을 확인했다면 `--initialize-from=team-v1-zone-003`으로 바꾼다.

```bash
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/team-selfplay.yaml" \
  --results-dir="$trainer_dir" --run-id=team-v1-selfplay-001 \
  --initialize-from=team-v1-zone-002 \
  --num-envs=1 --base-port=5004 --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

최근·과거 상대를 혼합하고 50,000스텝마다 학습 진영을 바꾼다. 평균 보상/ELO만으로 완료를 판단하지 않는다. Lesson=SelfPlay의 고정 상대 평가와 중간 모델 평가를 수행한다. 최종 후보는 Combat·Zone 조건으로도 재평가해 퇴행을 확인한다.

## 저장·재개·중간 모델

체크포인트는 Tactics 003과 Zone 003에서 **10,000 상위 스텝마다**, 다른 단계에서 **25,000 상위 스텝마다** `.onnx`와 `.pt`를 저장한다. 처리한 trajectory 때문에 파일명 스텝은 정확한 배수와 다를 수 있다. 종료 시 최종 모델도 저장한다.

```text
PresentationArchives/Trainer/<run-id>/
  SquadTactics.onnx
  SquadTactics/
    SquadTactics-<실제스텝>.onnx
    SquadTactics-<실제스텝>.pt
    checkpoint.pt
```

중간 ONNX를 평가 씬의 Candidate Model에 지정할 수 있다. 중간 모델로 다음 단계를 학습하려면 해당 `.pt`를 **별도 실행 ID**의 `SquadTactics/checkpoint.pt`로 복사하고 그 ID를 `--initialize-from`에 지정한다. ONNX는 학습 재개 파일이 아니다. 기존 최종 파일을 덮어쓰지 않는다.

같은 실험을 재개할 때는 위 명령에서 `--initialize-from`을 제거하고 `--resume`을 붙인다. 같은 씬·Run ID를 사용한다. 모델/옵티마이저는 복원하지만 Unity 경기는 새로 시작한다.

## 다른 PC에서 100경기 평가

1. Python 트레이너와 Play를 멈춘다. 평가 PC에 학습한 `SquadTactics.onnx` 또는 중간 ONNX를 가져온다.
2. **Team_00_Evaluation** 씬을 연다. 평가 씬은 경기장 1개·3대3이다.
3. World에서 `Evaluation=true`, `Evaluation Rounds=100`, 해당 `Lesson`을 지정한다. `Worker Model`은 학습 때의 Zone 001 그대로다.
4. **규칙 기준 평가:** Candidate/Opponent Model을 비우고 Candidate/Opponent Baseline을 둘 다 Rule로 지정해 저장한다. `Tools > Reinforcement > Team > Evaluate assigned models (100 rounds)`를 실행한다. 100경기 후 자동 종료하며 결과 경로를 기록한다.
5. **학습 모델 평가:** Candidate Model에 학습한 상위를 지정한다. Opponent Model은 비우고 Opponent Baseline=Rule을 유지한다. Lesson·시드·하위 모델·경기 수를 바꾸지 않고 다시 같은 메뉴를 실행한다.
6. **개인 PPO 3명 기준:** Candidate Model을 비우고 Candidate Baseline=Individual로 평가한다. 상대는 Rule을 유지한다. 상위 명령 없이 기존 Zone PPO만 사용하는 비교군이다.
7. 50개 상황을 진영 교대로 100경기 평가하며 짝마다 같은 배치·사격 시드를 쓴다. 최종 확인은 별도 Seed(예: 1001)로 기준과 학습팀을 모두 다시 평가한다.

결과는 `PresentationArchives/06_team/team-eval-<lesson>/<session-id>/manifest.json`과 `rounds.jsonl`에 저장된다. 같은 모델명이어도 덮어쓰지 않는다. manifest에 모델 경로와 SHA-256을 기록한다.

팀 승률과 함께 참가자 1명당 평균 생존시간·발사/실제 피해 명중 수·엄폐 활용 교전 비율·자기장 피해·중앙 도달·명령별 지속 시간을 기록한다. 엄폐는 기존 `DuelMetrics`의 사격 사건 기반 교전을 상대별 9쌍으로 나누고, 상대 사격선을 등록된 엄폐물이 0.5초 이상 차단했는지 평가한다. 교전이 없으면 엄폐 비율은 N/A다. 이 추가 평가는 단일 경기장 평가에서만 수행해 16개 학습 경기장의 물리 질의를 늘리지 않는다.

로그를 서버나 평가 PC에서 확인한다. 이 명령은 Unity·정책 추론·학습을 실행하지 않는다.

```bash
.venv/bin/python -m reinforce_arena.team_check "<학습 모델 평가 세션 경로>" \
  --baseline "<같은 Lesson·시드의 규칙 기준 평가 세션 경로>"
```

Combat은 baseline 없이 기본 연결 기준을 검사할 수 있다. 이후 단계는 같은 하위 모델·상대·시드·환경의 기준 평가가 필요하다. 미완료·중복 경기·진영 교환 오류·비정상 수치·환경 불일치는 통과로 처리하지 않는다.

초기 운영 기준은 실제 피해 발생 80% 이상, 경로 실패 5% 이하, Combat 이후 승률 55% 이상 및 기준보다 5%p 이상 개선이다. Zone/SelfPlay에는 자기장 사망이 발생한 경기가 20% 이하이고 평균 팀 자기장 피해가 기준보다 10HP 넘게 늘지 않는 조건을 더했다. 이는 **제안된 진급 기준이며 수렴·통계적 유의성의 증명은 아니다.** 실패하면 원인을 수정하고 실험 버전을 구분한다.

### 집결 경로 비교

`Team_00_Evaluation`의 `Team Training World`에서 `Lesson=Zone`, `Evaluation=켬`, `Zone Pressure Evaluation=끔`, `Evaluation Rounds=100`을 설정한다. `Candidate Model`은 팀 Zone 002의 `team-v1-zone-002/SquadTactics.onnx`, `Opponent Model=None`, `Opponent Baseline=Rule`, `Worker Model`은 기존 1대1 PPO다.

시드 42에서 `Cover Rally Evaluation`을 끈 뒤 한 번, 켠 뒤 한 번 평가한다. 시드 1001에서도 반복한다. 두 평가에서 `Cover Rally Both Teams`는 끈다. 그러면 후보팀만 엄폐를 경유할 수 있고, Rule 상대는 기존 경로를 사용한다. 경로는 깃발 쪽 시야를 기준으로 평가하며 직행보다 20% 이내로 길어지는 경유 경로만 허용한다. 적을 발견하면 기존 교전 전환을 사용한다.

양 팀의 이동을 비교할 때는 `Candidate Model`과 `Opponent Model`에 모두 팀 Zone 002의 `SquadTactics.onnx`를 넣는다. 각 시드에서 두 옵션을 모두 끈 직행 대결과 모두 켠 엄폐 경유 대결을 각 100경기 진행한다. 이때 집결 중 받은 피해와 첫 중앙 도달 시간은 양 팀을 함께 집계하고, 경기 길이와 함께 비교한다. 어느 팀이 먼저 중앙에 들어오는지와 엄폐를 택했을 때 이동이 과도하게 돌아가는지는 평가 화면에서 확인한다.

두 경로를 같은 시드끼리 비교한다. `rallyDetours`는 경유 경로 선택 횟수, `rallyTransitDamage`는 집결 중 상대에게 받은 피해, `rallyTransitSeconds`는 집결 이동 시간이다. 모두 팀별 값이며 `candidateTeam` 인덱스를 사용한다. 중앙 도달률과 최초 도달 시간은 `startedInside`와 `firstEntrySeconds`, 안정성은 승패와 경로 실패율로 확인한다. 경유 옵션이 다른 평가는 일반 모델 진급 검사에서 구분된다.

### 교전 중 엄폐 미리보기

`Team_00_Evaluation`에서 양쪽 모델에 팀 Zone 002의 `SquadTactics.onnx`를 지정한다. `Lesson=Zone`, `Evaluation=켬`, `Zone Pressure Evaluation=끔`을 유지하고 `Cover Rally Evaluation`과 `Cover Rally Both Teams`를 끈다. `Combat Cover Evaluation`을 켜고 일반 Play를 누르면 경기 속도로 볼 수 있다. Scene 뷰에서 Gizmos를 켜면 이동 중인 유닛과 목표 엄폐 지점이 하늘색 선으로 표시된다.

교전 중 적을 탐지한 유닛이 가까운 방해물로 시선이 차단되는 짧은 NavMesh 경로를 찾으면 양 팀 모두 엄폐로 이동할 수 있다. 도착, 경로 실패, 시간 초과, 자기장 위험 시 전투 PPO로 제어를 돌려준다. 엄폐 이동 시작과 도착 횟수는 경기 로그의 팀별 `combatCoverMoves`, `combatCoverArrivals`에 기록된다. 성능 비교는 이 옵션만 끄거나 켠 같은 모델·시드·배치의 평가로 한다.

교전 엄폐 규칙 2에서는 해당 캐릭터의 직전 목표에서 1.25m 이내인 위치에 경로 선택 비용을 더한다. 이 비용은 목표를 정한 시점부터 12초에 걸쳐 줄어든다. 유효한 대안이 없거나 같은 지점으로 가는 경로가 비용을 더해도 더 짧으면 다시 선택할 수 있다. 최근 지점을 실제로 다시 고른 횟수는 팀별 `combatCoverReselections`, 평가 규칙은 manifest의 `combatCoverVersion`에 기록된다.

## 관측·행동·보상 계약

상위 스키마는 `team-v1-65-5-zone-worker21`이다. X/Z 위치는 캐릭터 기준이며 256m로 나눠 [-1,1]로 제한한다. 아군 슬롯은 자기 팀 내 다음 두 멤버를 순환 순서로 고정한다.

| 인덱스 | 내용 |
| --- | --- |
| 0~20 | 기존 하위 관측 21개 |
| 21~40 | 아군 2명 × 생존1·체력비율1·상대XZ2·명령 one-hot5·적 관측1 |
| 41~52 | 적 3명 × 본인 관측1·팀 관측1·상대XZ2. 팀 전체가 놓치면 좌표0 |
| 53~55 | 깃발 상대XZ2·반경10m 내부 여부1 |
| 56~60 | 자신의 현재 명령 one-hot5 |
| 61~62 | 명령 경과 시간/300, 경기 남은 시간/300 |
| 63~64 | 경로 실패·도착 여부 |

행동 `[5]`: 0=자율 전투, 1=집결, 2/3=아군 슬롯 1/2 지원, 4=안전지대 후퇴. 사망 아군 지원과 자기장이 없는 단계의 후퇴는 마스킹한다. 현재 탐지 정보만 팀에 공유하며 상위 공유 정보로 하위의 적 관측·사격 조건을 조작하지 않는다.

팀 결과는 승리 +1/패배 -1/무승부0이다. 전투 피해에는 `±0.3×실제 적용 피해/피해 팀 시작 총체력`을 사용하며 자기장 피해는 자기 팀에만 음의 보상을 준다. 양·음의 피해 보상은 각각 팀당 0.3으로 제한한다. Tactics의 중앙 접근은 팀이 처음 적을 탐지하거나 전투 피해를 주고받기 전, 가장 가까운 생존자의 최단 거리 기록 갱신에만 경기 전체 최대 +0.03을 준다. 이후 적이 시야에서 사라져도 보상은 재개되지 않는다. 생존시간·명령 선택·진형 자체에는 보상을 주지 않는다.

전멸 또는 300초에 종료한다. 시간 종료는 생존자 수 → 남은 체력비율 합계 → 같으면 무승부다. 한 물리 스텝의 사격·자기장 결과를 처리한 뒤 판정한다. 사격 우선순위는 6명 사이에서 순환하며 완전한 동시 사격 모델은 아니다. 선탈락 상위 Agent는 비활성화하고 팀 경기는 계속한다. 실제 종료는 EndGroupEpisode, 통신 환경 리셋은 GroupEpisodeInterrupted다.

## Unity까지 서버에서 실행하려면

기본은 다른 PC의 Editor + 서버 Python이다. 서버에서 Unity도 실행하려면 단계 씬을 열고 `Tools > Reinforcement > Team > Build current training scene for Linux`를 사용한다. Linux Build Support가 필요하다. 빌드된 단계 디렉터리 전체를 서버에 복사한다.

```bash
chmod +x Builds/TeamTactics/combat/TeamTactics.x86_64
```

해당 단계의 학습 명령에 아래 옵션을 추가한다. 다른 단계는 경로도 바꾼다.

```bash
--env="Builds/TeamTactics/combat/TeamTactics.x86_64" --no-graphics
```

빌드 후 Run ID/시드를 바꿀 때는 학습 명령 마지막에 `--env-args --team-run-id=team-v1-combat-002 --team-seed=42`처럼 전달한다. 트레이너의 `--run-id`/`--seed`와 맞춘다. 빌드 실행의 경기 기록은 Console의 `Records:` 경로를 따른다. 기본적으로 빌드의 `TeamTactics_Data/김현석/PresentationArchives/06_team` 아래에 기록된다. Editor의 기록 경로와 다르다.

이때 PC Play는 누르지 않는다. Python 학습과 96명 시뮬레이션을 함께 처리하므로 서버 CPU/RAM과 실제 처리량을 확인해야 한다. 이번 구성 작업에서는 정책 추론·학습·Linux 빌드·성능 측정을 실행하지 않았다.
