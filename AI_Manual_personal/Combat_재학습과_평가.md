# Combat 재학습과 고정 상대 평가

## 변경 내용

기존 100,401스텝 모델은 41m 배치에서 A의 발사·피해 성공 6/10, 무발사 3/10이었다. 상대만 발사해도 생존과 첫 교전 보너스를 받을 수 있어 Combat 씬의 보상만 변경했다.

- 보너스가 켜져 있으면 각 참가자가 처음 실제 피해를 준 물리 스텝에 +0.20을 한 번 지급한다. 종료 시 가한 피해가 0이면 −0.10을 적용한다.
- Combat의 생존 시간·첫 교전 보너스는 제거했다. 승패와 정규화된 누적 피해 가중치(+0.4, −0.4)는 유지한다. 원본·Search·Final은 기존 보상을 사용한다.
- 관측과 행동 규격은 동일하다. 기존 체크포인트에서 새 실행을 시작할 수 있다.
- Unity Editor 기록과 환경·모델 보관본은 `Assets/김현석/PresentationArchives`에 둔다. 환경 ZIP에는 보관 폴더를 제외한다. 실행용 ONNX는 `Assets/김현석/Training/Data`에 둔다.

## GPU 0에서 추가 20,000스텝

PC와 서버에서 최신 develop을 받는다. 아래 블록은 Jupyter Bash에서 저장소 루트를 기준으로 실행한다. 기존 후보 ZIP에서 정확히 100,401스텝의 가중치를 꺼낸다. 새 실행은 스텝 0부터 센다. 체크포인트 간격은 5,000, 보관 개수는 10이다. 자기대전 저장 주기는 20,000이고 진영 교대는 50,000이므로 이번 실험 중에는 교대하지 않는다.

```bash
(
set -e
ROOT="Assets/김현석/PresentationArchives/Trainer"
.venv/bin/python - <<'PY'
from pathlib import Path
from zipfile import ZipFile
import yaml

base = Path("Assets/김현석")
archives = base / "PresentationArchives"
root = archives / "Trainer"
source = root / "near-100401" / "DuelPPO" / "checkpoint.pt"
source.parent.mkdir(parents=True, exist_ok=True)
with ZipFile(archives / "02_combat/arena-near-001/DuelPPO-100401.zip") as z:
    weights = z.read("arena-near-001/DuelPPO/DuelPPO-100401.pt")
if not source.exists():
    with source.open("xb") as f:
        f.write(weights)
if source.read_bytes() != weights:
    raise SystemExit("초기 모델이 보관본과 다릅니다.")
cfg = yaml.safe_load((base / "Training/Data/duel-ppo.yaml").read_text(encoding="utf-8"))
duel = cfg["behaviors"]["DuelPPO"]
duel.update(max_steps=20000, checkpoint_interval=5000, keep_checkpoints=10)
duel["self_play"].update(save_steps=20000, team_change=50000)
(root / "combat-002.yaml").write_text(yaml.safe_dump(cfg), encoding="utf-8")
PY
CUDA_VISIBLE_DEVICES=0 .venv/bin/mlagents-learn "$ROOT/combat-002.yaml" \
  --results-dir="$ROOT" --initialize-from=near-100401 --run-id=arena-near-002 \
  --seed=42 --torch-device=cuda:0 --timeout-wait=300
)
```

PC에서 기존 SSH 터널을 열고 Combat의 Use Python Policy를 켠다. Training Run Id를 arena-near-002로 저장한다. 서버가 5004 포트에서 기다리면 일반 Play로 학습한다. 중단 후 재개할 때는 같은 ID로 --initialize-from 대신 --resume을 사용한다.

## 후보 보관과 평가

1. 1만·2만 스텝 부근의 실제 파일 번호를 확인한다. 각 번호를 STEP에 넣고 `.venv/bin/python archive_model.py 02_combat "Assets/김현석/PresentationArchives/Trainer/arena-near-002" --step "$STEP"`을 실행한다.
2. 후보 ONNX를 PC의 Training/Data에 실행 ID와 스텝이 드러나는 고유 이름으로 넣는다. Combat 씬에서 OutdoorArenaLearningSession의 Candidate A에 후보를 지정한다. Opponent B를 비우면 기존 DuelPPO-100401을 사용한다. 두 칸 모두 비우면 기존 모델끼리 평가한다.
3. 씬을 저장한 뒤 Tools → Reinforcement → Evaluate Combat A vs B (10 rounds)를 누른다. 메뉴는 서버 없이 추론만 실행한다. Game 뷰에서 1배속과 20배속을 전환할 수 있다.
4. A가 실제 발사하고 피해를 준 경기가 8/10 이상이면 통과다. 중단 경기는 제외한다. 후보 비교 후 선정한 모델로 별도 10경기를 실행한다. Search는 현재 101m 고정 배치다.

## 기록 해석

변경 후 기존 모델끼리 실행한 검증 세션 `921ebd680fae4bda928b10f79024a5fc`는 8/10, 무발사 2경기, 1승 2패 7무였다. 양쪽 20개 기록에서 첫 피해 지급액과 종료 보너스를 검산했다. 가중치는 그대로이므로 이전 6/10과의 차이를 재학습 효과로 해석할 수 없다. 서버 원시 Trainer 폴더는 Git에서 제외하고 선택한 모델 ZIP을 공유한다.

Open results에서 evaluation.txt, manifest.json, rounds.jsonl을 확인한다. manifest에는 두 모델 경로와 보상 모드가 남는다. players 배열은 A, B 순서다.

- targetSeconds와 longestTargetSeconds는 표적 보유 총시간과 최장 연속 시간이다.
- fireRequests는 발사 입력이 꺼졌다 켜진 횟수다. fireHeldSeconds는 입력 유지 시간, fireWithTargetSeconds는 표적 보유와 입력이 겹친 시간이다. shots는 실제 발사 수다.
- firstDamageReward는 즉시 지급액, bonus는 종료 보너스다. firstReward와 secondReward는 승패와 두 보너스를 합친 값이다.
