# Capture: 깃발 도달부터 학습

**처음부터 전체 학습을 다시 진행할 때는 [CURRICULUM_TRAINING.md](CURRICULUM_TRAINING.md)의 5개 전용 씬·설정·명령을 사용한다.** 이 문서의 기존 개별 실험과 실행 ID는 보존한다.

점령 범위는 **노란색 반경 10m 경계선**으로 표시한다. Game 뷰에서는 학습·평가 중 지형 표면을 따라 표시되며, 좌상단에서 반경/지름과 A의 깃발까지 거리·Inside/Outside를 확인할 수 있다. 플레이 전 Scene 뷰에서도 Gizmos를 켜면 경계가 보인다. 경계는 판정과 같은 반경 상수를 사용하고 Collider나 관측을 추가하지 않는다.

`OutdoorArenaLearning_Capture`는 Combat 씬의 지형·엄폐물·깃발·NavMesh를 복사한 점령 이동 기초 씬이다. 기존 Combat·Search 씬은 유지한다. 자동 경로 이동은 사용하지 않는다.

## 학습 목표

- A만 학습한다. 상대 탐지·사격·자가대전·자기장 피해·축소를 제외한다. 기존 경기 관리자가 두 Agent를 요구하므로 B는 보이지 않는 로컬 대기 Agent로 남으며 Python에는 연결하지 않는다. B는 움직이거나 점령을 방해하지 않고 학습·평가 집계에서도 제외한다.
- 깃발 반경 10m에 A가 **처음 진입하면 즉시 성공(+1)**하고 새 에피소드를 시작한다. 60초 안에 도달하지 못하거나 A가 탈락하면 실패(−1)다. 이 단계는 장시간 점령 유지보다 도달을 먼저 가르친다.
- 기존 점령 보조 보상인 최초 접근 진척 최대 +0.1·첫 진입 +0.1도 적용한다. 성공 스텝에서 발생하는 짧은 유지 보상은 기존 상한 안에서 지급한다. 종료 전이의 핵심 보상은 ±1이다.
- A의 사격 행동을 마스킹하고 실제 전투 갱신도 호출하지 않는다. 깃발 이동을 배우는 동안 사격 행동은 학습 대상에서 제외한다.
- Combat/이전 Search에서 이미 검증된 스폰 위치를 재사용한다. 훈련 8곳은 깃발에서 약 17.5–35m, 평가 4곳은 약 13.7–42.2m다. 훈련과 평가 위치는 겹치지 않으며 원래 Search 보류 배치의 위치를 훈련에 사용하지 않는다.
- 훈련 시작 방향은 8경기마다 깃발 기준 0/90/180/270도로 바뀐다. 첫 8경기는 깃발 쪽을 보고 시작한다. 평가는 별도 4곳 × 시작 방향 5개(72도 간격)로 총 20회다. 고정된 전진 행동만 배우는지 함께 점검한다.

## AI가 받는 깃발 정보

관측 계약은 `duel-v3-21-5323-zone`, 행동 분기는 `[5,3,2,3]`으로 유지한다. **14–15번의 몸체 기준 중심 상대 X/Z가 깃발 방향 정보**다. 110m로 정규화한다. 실제 깃발과 자기장 중심의 수평 위치 일치를 검사한다. 목표 반경 10m는 고정 규칙이며 도달 보상으로 학습한다. 깃발 이미지를 시각적으로 분류하는 학습은 아니다.

기존 코드에서는 `Zone Enabled=false`이면 방향까지 0이 되므로, Capture는 중심 정보를 제공하는 정적인 110m 구역을 활성 상태로 둔다. 단계 배열은 비어 있고 피해량은 0이다. 학습 세션에서도 자기장을 진행하지 않는다. 외곽 시각화가 보여도 피해·축소는 없다. 상대 유무·상대 위치·발사 가능 관측은 0이다.

## 서버 Docker의 Jupyter 터미널

서버와 Unity PC가 같은 변경본을 사용해야 한다. 먼저 보존된 Combat의 21입력 이식본에서 시작한다. Combat 재학습이나 추가 가중치 변환은 필요하지 않다.

```bash
cd /workspace/data4/khs/Github/ReinforcementProject
.venv/bin/python -m pip install --no-deps -e "Assets/김현석/Training/Python"

CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/duel-ppo-capture.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=zone-v3-capture-001 \
  --initialize-from=zone-v3-combat-transfer-001 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

PC는 **`OutdoorArenaLearning_Capture`** 씬을 연다. `Use Python Policy=true`, `Use Capture Point=true`, `Capture Flag=Center Flag`, `Training Run Id=zone-v3-capture-001`이 저장되어 있다. 기존 5004 SSH 터널을 유지하고 서버가 기다리면 일반 Play한다. Search/Combat 씬에서 이 Capture 설정을 실행하지 않는다. Python은 자가대전 없는 설정에서 상대 Team 1이 들어오면 시작을 거부한다.

최대 50,000스텝은 기초 학습의 첫 예산이며 수렴 보장치가 아니다. 500스텝 요약, 2,500스텝 저장, 22개 보관이다. 중단 후에는 같은 Run ID에 `--resume`을 사용하고 `--initialize-from`은 제거한다. 스폰 순서는 새 프로세스에서 다시 시작한다.

## 다른 PC에서 평가

최종 모델 폴더를 같은 Trainer 위치로 가져온 뒤 `OutdoorArenaLearning_Capture`의 `Candidate A`를 비우고 저장한다. **Tools → Reinforcement → Evaluate Capture (20 rounds)**를 누르면 최신 `zone-v3-capture-<숫자>/DuelPPO.onnx`를 자동 지정한다. B 모델은 사용하지 않는다.

20회 중 16회 이상 도달하면 기초 기준 PASS다. 실패 횟수와 최초 진입 시간도 확인한다. 결과는 `PresentationArchives/05_capture/capture-eval-…/<session>/`에 저장된다. `Starting Search Tier`는 Capture에 사용하지 않는다.

- `manifest.json`: `rewardMode=capture-navigation-v1`, 깃발·60초 제한·진입 성공 규칙·정적 자기장·사용 모델을 기록한다.
- `rounds.jsonl`: `captureOnly=true`, `captureSuccess`, A의 이동 거리·점령 지표·보상을 기록한다. 기존 형식의 `FirstWins`는 A의 도달 성공, `SecondWins`는 A의 실패를 뜻하며 B와의 전투 승패가 아니다. players에는 A만 기록한다.
- `arena-report`: Capture 도달 성공률을 `capture_lesson_success_rate`로 별도 집계한다. Search의 단순 진입률이나 전투 승률과 구분한다.

## 도달이 안정된 뒤 Search

Capture 평가를 확인한 다음 기존 깃발 점령 Search에서 자기장·상대 경쟁을 추가한다. 모델 입력은 같으므로 바로 초기화할 수 있다.

```bash
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn \
  "Assets/김현석/Training/Data/duel-ppo-zone.yaml" \
  --results-dir="Assets/김현석/PresentationArchives/Trainer" \
  --run-id=zone-v3-search-capture-002 \
  --initialize-from=zone-v3-capture-001 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
```

PC도 `OutdoorArenaLearning_Search`로 바꾸고 `Training Run Id=zone-v3-search-capture-002`, `Starting Search Tier=1`로 맞춘다. Search에서 사격과 자가대전이 다시 활성화된다. Search의 보조 점령·완화된 자기장 설정은 [CAPTURE_TRAINING.md](CAPTURE_TRAINING.md)를 따른다. Capture PASS는 전투 능력 유지나 자기장 회피를 증명하지 않으므로 이 단계에서 실제 명중과 자기장 피해도 평가한다. 기존 Combat 원본과 이식본은 보존한다.

## 검증 범위

- 실제 C# 보상·도달 성공/실패 규칙의 독립 NUnit 검사 6/6 통과. 연동·마스크·Editor·Unity 테스트 소스의 C# 구문 검사도 통과했다.
- Python 집계·Capture의 잘못된 Team 연결 거부 검사 3/3 통과. 이 검사는 정책을 만들거나 추론하지 않는다. 기존 ML-Agents/protobuf/NumPy의 폐기 예정 API 경고가 출력되었다.
- Combat 대비 바뀐 씬 블록이 스폰 2개·환경 ID·학습 세션·자기장 설정의 5개뿐임을 확인했다. 지형·엄폐물·NavMesh·깃발은 그대로다. 훈련/평가 스폰 분리·설정·Python 구문·`git diff --check`도 확인했다.

로컬 학습·정책 추론·역전파·Unity Editor/Play 실행은 하지 않았다. 발사 마스크 및 실제 Capture 씬의 관측·성공·리셋 Unity 테스트도 추가했지만 실행하지 않았다. Unity 전체 컴파일·실제 경로 이동·서버 연결·학습 효과는 다른 PC와 서버에서 확인해야 한다.
