"""Expand the v2 shared-critic Combat checkpoint for v3 Search, without training."""
import argparse
from copy import deepcopy
import hashlib
import json
from pathlib import Path
import shutil
import tempfile

import torch


INPUT_WEIGHT = "network_body._body_endoder.seq_layers.0.weight"
GLOBAL_STEP = "_GlobalSteps__global_step"
NETWORKS = ("Policy", "Optimizer:critic")


def migrate_checkpoint(source):
    expected = {
        "version_number": (1,), "continuous_act_size_vector": (1,),
        "discrete_act_size_vector": (1, 4), "memory_size_vector": (1,),
        INPUT_WEIGHT: (128, 20),
        "network_body._body_endoder.seq_layers.0.bias": (128,),
        "network_body._body_endoder.seq_layers.2.weight": (128, 128),
        "network_body._body_endoder.seq_layers.2.bias": (128,),
        "value_heads.value_heads.extrinsic.weight": (1, 128),
        "value_heads.value_heads.extrinsic.bias": (1,),
    }
    for branch, size in enumerate((5, 3, 2, 3)):
        prefix = f"action_model._discrete_distribution.branches.{branch}"
        expected[prefix + ".weight"] = (size, 128)
        expected[prefix + ".bias"] = (size,)
    if set(source) != {*NETWORKS, "global_step", "Optimizer:value_optimizer"}:
        raise ValueError("Expected the v2 PPO shared-critic checkpoint modules")
    for name in NETWORKS:
        state = source[name]
        if set(state) != set(expected):
            raise ValueError(f"Unsupported {name} keys (normalization/memory/architecture)")
        for key, shape in expected.items():
            value = state[key]
            if not isinstance(value, torch.Tensor) or tuple(value.shape) != shape or not torch.isfinite(value).all():
                raise ValueError(f"Invalid v2 tensor: {name}/{key}; expected {shape}")
        if (state["discrete_act_size_vector"].tolist() != [[5, 3, 2, 3]]
                or state["continuous_act_size_vector"].item() != 0
                or state["memory_size_vector"].item() != 0):
            raise ValueError("Expected discrete [5,3,2,3] without recurrent memory")
    if any(not torch.equal(source[NETWORKS[0]][key], source[NETWORKS[1]][key]) for key in expected):
        raise ValueError("Policy and shared critic disagree; refusing ambiguous migration")
    step = source["global_step"]
    if set(step) != {GLOBAL_STEP} or tuple(step[GLOBAL_STEP].shape) != (1,):
        raise ValueError("Invalid checkpoint step")
    optimizer = source["Optimizer:value_optimizer"]
    if set(optimizer) != {"state", "param_groups"}:
        raise ValueError("Invalid Adam optimizer state")

    result = {}
    for name in NETWORKS:
        result[name] = dict(source[name])
        weight = source[name][INPUT_WEIGHT]
        result[name][INPUT_WEIGHT] = torch.cat((weight, weight.new_zeros((128, 1))), dim=1)
    result["global_step"] = {GLOBAL_STEP: torch.zeros_like(step[GLOBAL_STEP])}
    # Adam moments have the old input shape; PPO resets the learning-rate schedule at step 0.
    result["Optimizer:value_optimizer"] = {"state": {}, "param_groups": deepcopy(optimizer["param_groups"])}
    return result


def migrate_file(checkpoint, output_run):
    checkpoint, output_run = Path(checkpoint), Path(output_run)
    if output_run.exists():
        raise FileExistsError(f"Output run already exists; use a new name: {output_run}")
    source = torch.load(checkpoint, map_location="cpu", weights_only=True)
    converted = migrate_checkpoint(source)
    report = dict(source=str(checkpoint), source_sha256=hashlib.sha256(checkpoint.read_bytes()).hexdigest(),
                  source_schema="duel-v2-20-5323-zone", target_schema="duel-v3-21-5323-zone",
                  source_step=int(source["global_step"][GLOBAL_STEP].item()), target_step=0,
                  added_observation=20, added_weights="zero", adam_moments_reset=True,
                  optimizer_updates=0, inference_calls=0)
    output_run.parent.mkdir(parents=True, exist_ok=True)
    staging = Path(tempfile.mkdtemp(prefix=".zone-transfer-", dir=output_run.parent))
    try:
        (staging / "DuelPPO").mkdir()
        torch.save(converted, staging / "DuelPPO/checkpoint.pt")
        (staging / "migration.json").write_text(json.dumps(report, indent=2) + "\n")
        staging.rename(output_run)
    finally:
        if staging.exists():
            shutil.rmtree(staging)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--checkpoint", type=Path, required=True)
    parser.add_argument("--output-run", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(migrate_file(args.checkpoint, args.output_run), indent=2))


if __name__ == "__main__":
    main()
