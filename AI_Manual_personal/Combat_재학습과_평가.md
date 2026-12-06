# Combat 재학습과 고정 상대 평가

## 변경 내용

Combat 41m에서 새 보상을 사용해 처음부터 학습한다.

- 보너스가 켜져 있으면 각 참가자가 처음 실제 피해를 준 물리 스텝에 +0.20을 한 번 지급한다. 종료 시 가한 피해가 0이면 −0.10을 적용한다.
- Combat의 생존 시간·첫 교전 보너스는 제거했다. 승패와 정규화된 누적 피해 가중치(+0.4, −0.4)는 유지한다. 원본·Search·Final은 기존 보상을 사용한다.
- 관측과 행동 규격은 동일하다.
- Unity Editor 기록과 환경·모델 보관본은 `Assets/김현석/PresentationArchives`에 둔다. 환경 ZIP에는 보관 폴더를 제외한다. 실행용 ONNX는 `Assets/김현석/Training/Data`에 둔다.

## GPU 0에서 최대 100,000스텝

PC와 서버에서 최신 develop을 받는다. 아래 블록은 Jupyter Bash에서 저장소 루트를 기준으로 실행한다. 새 가중치로 시작한다. 저장 간격은 5,000스텝, 보관 개수는 10개다. 자기대전 저장 주기는 20,000, 진영 교대 주기는 50,000이다.

```bash
(
set -e
ROOT="Assets/김현석/PresentationArchives/Trainer"
.venv/bin/python - <<'PY'
from pathlib import Path
import yaml

base = Path("Assets/김현석")
archives = base / "PresentationArchives"
root = archives / "Trainer"
root.mkdir(parents=True, exist_ok=True)
cfg = yaml.safe_load((base / "Training/Data/duel-ppo.yaml").read_text(encoding="utf-8"))
duel = cfg["behaviors"]["DuelPPO"]
duel.update(max_steps=100000, checkpoint_interval=5000, keep_checkpoints=10)
duel["self_play"].update(save_steps=20000, team_change=50000)
(root / "combat-002.yaml").write_text(yaml.safe_dump(cfg), encoding="utf-8")
PY
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn "$ROOT/combat-002.yaml" \
  --results-dir="$ROOT" --run-id=arena-near-002 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
)
```

PC에서 기존 SSH 터널을 열고 Combat의 Use Python Policy를 켠다. Training Run Id를 arena-near-002로 저장한다. 서버가 5004 포트에서 기다리면 일반 Play로 학습한다. 중단 후 재개할 때는 같은 ID로 --resume을 사용한다.

## 후보 보관과 평가

1. 평가할 체크포인트의 실제 파일 번호를 확인한다. 각 번호를 STEP에 넣고 `.venv/bin/python archive_model.py 02_combat "Assets/김현석/PresentationArchives/Trainer/arena-near-002" --step "$STEP"`을 실행한다.
2. 후보 ONNX를 PC의 Training/Data에 실행 ID와 스텝이 드러나는 고유 이름으로 넣는다. Combat 씬에서 OutdoorArenaLearningSession의 Candidate A에 후보를 지정한다. Opponent B를 비우면 A와 같은 모델을 사용한다. 후보를 비교할 때는 B에 같은 체크포인트를 지정한다.
3. 씬을 저장한 뒤 Tools → Reinforcement → Evaluate Combat A vs B (10 rounds)를 누른다. 메뉴는 서버 없이 추론만 실행한다. Game 뷰에서 1배속과 20배속을 전환할 수 있다.
4. A가 실제 발사하고 피해를 준 경기가 8/10 이상이면 통과다. 중단 경기는 제외한다. 후보 비교 후 선정한 모델로 별도 10경기를 실행한다. Search는 현재 101m 고정 배치다.

## 기록 해석

서버 원시 Trainer 폴더는 Git에서 제외하고 선택한 모델 ZIP을 공유한다.

Open results에서 evaluation.txt, manifest.json, rounds.jsonl을 확인한다. manifest에는 두 모델 경로와 보상 모드가 남는다. players 배열은 A, B 순서다.

- targetSeconds와 longestTargetSeconds는 표적 보유 총시간과 최장 연속 시간이다.
- fireRequests는 발사 입력이 꺼졌다 켜진 횟수다. fireHeldSeconds는 입력 유지 시간, fireWithTargetSeconds는 표적 보유와 입력이 겹친 시간이다. shots는 실제 발사 수다.
- firstDamageReward는 즉시 지급액, bonus는 종료 보너스다. firstReward와 secondReward는 승패와 두 보너스를 합친 값이다.
