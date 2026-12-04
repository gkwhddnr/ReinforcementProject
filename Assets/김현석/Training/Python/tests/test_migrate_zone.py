from copy import deepcopy
import hashlib
import json
from pathlib import Path

import pytest
import torch

from reinforce_arena.migrate_zone import GLOBAL_STEP, INPUT_WEIGHT, NETWORKS, migrate_checkpoint, migrate_file


SOURCE = Path(__file__).resolve().parents[3] / "PresentationArchives/Trainer/zone-v2-combat-001/DuelPPO/checkpoint.pt"


def test_real_combat_transfer_preserves_all_weights_and_resets_training_state(tmp_path):
    before = hashlib.sha256(SOURCE.read_bytes()).hexdigest()
    output = tmp_path / "zone-v3-combat-transfer-001"
    report = migrate_file(SOURCE, output)
    source = torch.load(SOURCE, map_location="cpu", weights_only=True)
    target = torch.load(output / "DuelPPO/checkpoint.pt", map_location="cpu", weights_only=True)
    for name in NETWORKS:
        assert set(source[name]) == set(target[name])
        for key, old in source[name].items():
            new = target[name][key]
            if key == INPUT_WEIGHT:
                assert new.shape == (128, 21)
                assert torch.equal(new[:, :20], old)
                assert torch.count_nonzero(new[:, 20]).item() == 0
            else:
                assert torch.equal(new, old)
    assert target["global_step"][GLOBAL_STEP].item() == 0
    assert target["Optimizer:value_optimizer"]["state"] == {}
    assert target["Optimizer:value_optimizer"]["param_groups"] == source["Optimizer:value_optimizer"]["param_groups"]
    assert report["source_step"] == source["global_step"][GLOBAL_STEP].item() == 100103
    assert json.loads((output / "migration.json").read_text()) == report
    assert report["source_sha256"] == before == hashlib.sha256(SOURCE.read_bytes()).hexdigest()
    with pytest.raises(FileExistsError):
        migrate_file(SOURCE, output)


def test_migration_rejects_wrong_width_shared_critic_mismatch_and_invalid_weights():
    source = torch.load(SOURCE, map_location="cpu", weights_only=True)
    converted = migrate_checkpoint(source)
    with pytest.raises(ValueError, match="expected"):
        migrate_checkpoint(converted)
    mismatch = deepcopy(source)
    # The original two modules share storage, so replace the tensor before changing it.
    mismatch["Optimizer:critic"][INPUT_WEIGHT] = source["Policy"][INPUT_WEIGHT].clone() + 1
    with pytest.raises(ValueError, match="disagree"):
        migrate_checkpoint(mismatch)
    invalid = deepcopy(source)
    invalid["Policy"][INPUT_WEIGHT][0, 0] = float("nan")
    with pytest.raises(ValueError, match="Invalid v2 tensor"):
        migrate_checkpoint(invalid)
