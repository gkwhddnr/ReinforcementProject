# 처음부터 5단계 학습

Unity 6000.3.28f1 / ML-Agents 4.2.0. 모든 단계는 `duel-v3-21-5323-zone`의 21개 관측과 행동 `[5,3,2,3]`을 사용한다. **1단계는 무작위 가중치로 새로 시작**하고 이후에는 바로 앞 단계의 가중치를 가져온다. 기존 zone-v2/v3 실험과 Combat 이식본은 사용하거나 덮어쓰지 않는다. 별도 가중치 이식이 필요하지 않다.

| 단계 | Unity 씬 | 새 Run ID | 기본 과제 통과 기준 |
| --- | --- | --- | --- |
| 1 | `Curriculum_01_Combat` | `curriculum-v3-combat-001` | A가 10경기 중 8경기 이상 실제 피해 |
| 2 | `Curriculum_02_CaptureFlat` | `curriculum-v3-capture-flat-002` | A가 20회 중 16회 이상 깃발 도달 |
| 3 | `Curriculum_03_CaptureMap` | `curriculum-v3-capture-map-001` | 같은 도달 기준을 기존 지형·엄폐물에서도 충족 |
| 4 | `Curriculum_04_Search` | `curriculum-v3-search-001` | 자기장 피해 없이 20경기 중 14경기 이상 실제 피해 |
| 5 | `Curriculum_05_Zone` | `curriculum-v3-zone-001` | 20경기 중 14경기 이상 실제 피해 + A의 자기장 사망 4회 이하 |

위 기준은 이 프로젝트의 초기 진급 기준이다. 수렴이나 모든 배치에서의 일반화를 보장하지 않는다. **2–5단계는 같은 모델의 Combat 재평가도 통과해야 한다.** 5단계는 같은 조건·고정 상대에서 이전 Search 모델 대비 자기장 피해와 외부 체류 시간이 증가하지 않았는지도 확인한다.

## 씬의 차이

- Combat: 기존 약 41m 전투 배치. 두 Agent와 사격·자가대전을 사용하며 자기장과 점령 보조 목표는 끈다.
- Capture Flat: 중앙 학습 구역의 지형·엄폐물을 제거한 평지. 훈련은 아래 v2의 4개 난도로 진행하고, 평가는 기존 별도 방향·반경 20/30/35/40m의 4개 위치를 유지한다. A만 학습하고 B는 보이지 않는 로컬 대기 Agent다. 깃발 반경 10m 진입 +1, 60초 미도달 −1이며 사격은 마스킹한다.
- Capture Map: 기존 맵의 지형·엄폐물에서 도달을 학습한다. 앞서 검증된 훈련 8곳·보류 평가 4곳을 사용한다. 목표와 성공·실패 판정은 평지와 같고, 기존 최초 접근 +0.1·진입 +0.1·짧은 유지 보상을 사용한다. 평지 v2 보상은 이 단계에 적용하지 않는다.
- Search: 상대와 중앙 깃발을 두고 이동·교전한다. 구역은 110m로 고정하며 피해·축소는 없다. 기존 수색 Tier와 점령 보조 보상·진급 조건을 사용한다.
- Zone: Search에 30초 축소 4회·중간 대기 20초·밖에서 1초당 5 피해를 추가한다. 180초에 반경 25m까지 줄어 깃발 주변 교전 공간을 남긴다. 이 단계 안에서 자기장 난도를 자동으로 더 높이지는 않는다.

Capture/정적 Search는 깃발 방향 관측을 유지하기 위해 구역 컴포넌트를 활성 상태로 둔다. 14–15번이 깃발 중심의 상대 X/Z다. 파란 외곽 시각화가 보여도 이 단계에는 피해·축소가 없다. 노란 선이 실제 점령 반경 10m다. 스크립트가 목표로 강제 이동시키지 않으며 AI가 이동·회전을 선택한다.

평지 씬은 원본 TerrainData/NavMesh 에셋을 수정하지 않는다. 다른 PC에서 Play할 때 `FlatCaptureArena`가 별도 메모리상의 평지 TerrainData와 NavMesh를 만든다. 원본 엄폐물·나무 등은 평지 씬에 포함하지 않았다. 기존 ArenaEnvironment의 엄폐 등록 검증을 만족시키기 위한 외곽 Collider 1개는 (65,65)에 두어 중앙 학습 구역 밖으로 분리했다. 외곽 경계와 중앙 깃발은 남긴다. 편집 상태의 Terrain/Collider는 꺼져 있으며 Play할 때 평지로 활성화된다.

## 공통 준비

아래는 서버 Docker의 Jupyter **터미널**에서 실행하는 Bash다. Unity PC도 같은 변경본을 사용하고 기존 5004 SSH 터널을 유지한다.

```bash
cd /workspace/data4/khs/Github/ReinforcementProject
.venv/bin/python -m pip install --no-deps -e "Assets/김현석/Training/Python"
```

각 단계마다 Unity Play를 멈추고 **표의 해당 씬**을 연다. 씬에는 `Use Python Policy=true`와 해당 `Training Run Id`가 저장되어 있다. Capture/평지/수색 모드는 씬에 저장된 `Curriculum Stage`로 구분한다. 서버와 PC 단계 번호가 다르면 환경 파라미터 검사에서 중단한다. 서버에 `Listening on port 5004`가 뜨면 일반 Play를 누른다. 평지 NavMesh 생성에는 잠시 시간이 걸릴 수 있다.

## 1. Combat 새 학습

```bash
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/curriculum-combat.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=curriculum-v3-combat-001 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

`--initialize-from`, `--resume`, `--force`를 붙이지 않는다. 기존 실행 ID가 있으면 새 번호를 사용한다. 학습 예산은 100,000스텝, 저장은 5,000스텝 간격이다.

## 2. 평지 Capture

1단계 평가가 통과했을 때 실행한다. PC는 `Curriculum_02_CaptureFlat`이다. 실패한 평지 001을 재개하거나 초기 가중치로 사용하지 않고, **Combat 001에서 새 평지 002를 시작**한다. PC의 `Training Run Id`도 002로 저장되어 있다.

```bash
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/curriculum-capture-flat.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=curriculum-v3-capture-flat-002 \
  --initialize-from=curriculum-v3-combat-001 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

### 평지 v2에서 수정한 원인과 학습 난도

001은 50,339스텝 후 훈련 완료 87회 중 12회, 보류 평가 20회 중 1회 성공했다. 평가에서 평균 약 262m를 이동했으므로 정지 문제는 아니다. 설정과 최종 모델 파일은 일치했다. 정적인 중심 방향은 기존 14–15번 관측으로 전달되며, 사격은 차단되고 자기장 피해는 없었다. 관측 누락의 증거는 없지만 당시 관측·행동 시계열이 없어 원인을 하나로 확정하지 않는다.

코드에서 확인한 개선 대상은 처음부터 25m에서 90도 단위 방향을 섞은 난도와, 새로운 최단거리에서만 지급되고 합계가 0.1인 약한 접근 보상이다. 멀어질 때 접근 보상이 회수되지 않았고 시간 비용도 없었다. 성공 경험이 적은 상태에서 해당 배치를 고정한 점을 먼저 수정했다.

| 내부 난도 | 깃발 중심에서 스폰 거리 | 시작 방향 |
| --- | --- | --- |
| 1 | 12m — 점령 경계에서 2m 밖 | 깃발을 바라봄 |
| 2 | 16m | 0/−45/+45도 |
| 3 | 25m | 0/90/180/270도 |
| 4 | 20/30/35/40m | 각 거리에서 0/90/180/270도 |

각 난도에서 최소 20회를 진행하고 최근 20회 중 16회 성공해야 다음 난도로 올라간다. 각 난도는 훈련용 8개 방향을 사용하며 평가지점은 사용하지 않는다. 실패하면 현재 난도를 유지한다. `startingCaptureTier`는 기본 1이다. 중단 재개 시 마지막 `rounds.jsonl`의 `captureTier`와 Console의 진급 메시지에 맞춰 Inspector에서 복구한다. 성공률 창은 Play 재시작 때 초기화되므로 다시 기준을 충족해야 한다. 학습 중 Game 화면에 현재 난도와 성공률이 표시된다. 스텝 수만으로 난도가 올라가거나 다음 씬으로 전환되지는 않는다.

평지에만 적용되는 `flat-capture-navigation-v2`는 매 물리 스텝의 거리 진척을 보상한다. 점령 경계까지 남은 시작 거리 대비 현재 진척에 따라 접근 보상 누계가 0~0.5가 되며, 후퇴하면 그만큼 음의 보상을 준다. 같은 거리로 돌아오면 접근 보상 합계는 0이고, 시간 비용은 초당 −0.002다. 처음보다 멀어지면 진척은 0으로 제한한다. 진입 +0.1·성공 +1·시간초과 −1은 유지하며, 성공 스텝의 기존 짧은 유지 보상도 그대로다. 성공 전에 경계 밖에서 버티면 총보상은 음수가 된다. 보상 비활성화 시 보상·시간 비용은 모두 0이다.

관측 21개·행동·회전 속도·점령 반경·평가 배치는 유지하므로 가중치 변환은 필요 없다. 강제 이동·자동 조향·정답 행동 주입은 사용하지 않는다. `rounds.jsonl`에는 난도와 시작/최단/종료 거리, 시간 비용을 추가해 재실패 시 접근과 후퇴를 구분한다. 기존 Combat/맵 Capture/Search/Zone의 보상은 유지한다.

## 3. 현재 맵 Capture

평지 도달 평가와 해당 모델의 Combat 재평가가 모두 통과했을 때 실행한다. PC는 `Curriculum_03_CaptureMap`이다.

```bash
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/curriculum-capture-map.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=curriculum-v3-capture-map-001 \
  --initialize-from=curriculum-v3-capture-flat-002 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

Capture 두 단계는 A만 학습하므로 자가대전을 끈다. 평지 v2는 100,000스텝 예산·2,500스텝 저장·42개 보존이고, 맵 Capture는 50,000스텝·2,500스텝 저장이다. 예산 증가는 난도별 경험 확보용이며 수렴을 보장하지 않는다. 스텝 완료만으로 다음 단계로 넘어가지 않는다.

## 4. 자기장 피해 없는 Search

현재 맵 도달 평가와 Combat 재평가가 통과했을 때 실행한다. PC는 `Curriculum_04_Search`다.

```bash
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/curriculum-search.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=curriculum-v3-search-001 \
  --initialize-from=curriculum-v3-capture-map-001 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

여기서 사격과 자가대전이 다시 활성화된다. 발견·사격 요청만으로 통과하지 않고 실제 피해가 발생해야 한다. Search/Zone은 각 100,000스텝 예산·5,000스텝 저장이다.

## 5. 자기장 추가

Search 평가와 Combat 재평가가 통과한 뒤, 먼저 아래 평가 절차에 따라 Search 모델을 Zone 씬에서 평가해 기준 기록을 남긴다. 이후 PC를 `Curriculum_05_Zone`으로 맞추고 학습한다.

```bash
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/curriculum-zone.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=curriculum-v3-zone-001 \
  --initialize-from=curriculum-v3-search-001 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

## 단계 평가와 Combat 능력 재확인

평가 PC에 결과 폴더를 같은 Trainer 위치로 가져온다. 해당 씬의 `Candidate A`와 `Opponent B`를 비우고 저장한 뒤 **Tools → Reinforcement → Curriculum → 해당 번호 Evaluate** 메뉴를 실행한다. 새 `curriculum-v3-…-<숫자>` 계열의 최종 모델만 자동 선택한다. 기존 `zone-v3-…` 모델은 이 메뉴에서 자동 선택하지 않는다. 직접 지정한 A/B는 유지한다.

2–5단계 모델의 Combat 재평가는 `Curriculum_01_Combat`에서 **Candidate A=현재 단계 모델, Opponent B=1단계 Combat의 최종 모델**로 직접 지정하고 저장한 다음 `1 Evaluate Combat`을 누른다. 메뉴는 지정된 A/B를 그대로 사용한다. 주 평가와 Combat 재평가에서 반드시 동일한 A 파일을 선택한다. 다른 단계 학습 중에도 가중치 전체가 갱신되므로 전투 성능 유지는 평가로 확인한다.

Zone 기준 평가와 최종 평가는 둘 다 `Curriculum_05_Zone`에서 한다. 기준 기록은 A=4단계 Search, B=4단계 Search로 20경기를 저장한다. 최종 평가는 A=5단계 Zone, **B는 같은 Search 모델로 고정**한다. 기준 평가 후에는 A를 새 모델로 바꾸거나 비워서 자동 선택하고 B는 유지한다. 자기장·시드·스폰·설정을 바꾸면 비교할 수 없다.

기록 폴더는 기존 `02_combat`, `05_capture`, `03_search` 분류를 사용하고, `manifest.json`의 `curriculumStage`와 Run ID로 세부 단계를 구분한다. Capture는 도달 성공률을, Search/Zone은 실제 피해 경기 수·깃발 진입·자기장 사망을 표시한다. 화면의 PASS는 해당 과제 기준이며, Combat 재평가와 Zone 기준 비교를 포함한 전체 진급 판정은 아래 도구로 확인한다.

## JSON 기록만 읽는 진급 검사

이 명령은 Unity·추론·학습을 실행하지 않는다. 평가 세션 디렉터리에는 `manifest.json`, `rounds.jsonl`이 있어야 한다.

```bash
# 1단계
.venv/bin/python -m reinforce_arena.curriculum_check combat "<Combat 평가 세션 디렉터리>"

# 2단계. 3단계는 capture-map, 4단계는 search로 바꾼다.
.venv/bin/python -m reinforce_arena.curriculum_check capture-flat \
  "<현재 단계 평가 세션 디렉터리>" --combat "<같은 모델의 Combat 재평가 세션 디렉터리>"

# 5단계
.venv/bin/python -m reinforce_arena.curriculum_check zone \
  "<Zone 최종 평가 세션 디렉터리>" \
  --combat "<같은 모델의 Combat 재평가 세션 디렉터리>" \
  --baseline "<Search 모델을 Zone에서 평가한 기준 세션 디렉터리>"
```

완료 경기 수·중복·관측 규격·잘못된 수치·선택한 단계·모델 A 일치를 검사한다. 2–5단계는 Combat 재평가가 없거나 실패하면 통과시키지 않는다. Zone은 기준 평가와 같은 상대·환경 조건을 요구하고 평균 자기장 피해나 외부 체류가 늘면 통과시키지 않는다. `passed: true`와 종료 코드 0일 때 다음 단계로 진행한다. 경계에 걸린 결과는 추가 평가로 재현성을 확인한다.

실행 ID는 위 예시를 사용한다(평지만 수정판 002). 새 실험은 현재 단계의 실행 ID·실제 초기화할 직전 단계 ID·PC Training Run Id를 정확하게 맞춘다. 중단 재개는 같은 실행 ID에 `--resume`을 붙이고 `--initialize-from`을 제거한다. 실패한 평가를 스텝 완료로 대체하지 않는다. 필요하면 같은 단계의 학습 예산을 늘려 이어 학습한 뒤 다시 평가한다. 단계 전환과 학습 실행은 사용자가 서버/PC에서 진행하며 자동으로 씬을 바꾸거나 다음 학습을 시작하지 않는다.

## 검증 범위

개발 PC에서 C# 독립 테스트 12개와 Python 로그·설정 테스트 6개가 통과했다. 변경 C#의 구문, 5개 씬의 내부 참조와 메타데이터, 5개 설정의 실제 ML-Agents 파싱도 확인했다. 학습·정책 추론·Unity Editor/Play·NavMesh 생성은 실행하지 않았다. Unity 전체 컴파일·평지 NavMesh 생성·실제 이동·통신 단계 검사·학습 효과는 다른 PC와 서버에서 확인해야 한다. 기존 실험·에셋·모델은 보존한다.
