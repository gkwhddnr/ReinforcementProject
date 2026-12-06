"""Exercise real Unity observations/actions/reset without optimizer updates."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile

import numpy as np
import yaml
from mlagents.plugins.trainer_type import register_trainer_plugins
from mlagents.trainers.behavior_id_utils import BehaviorIdentifiers
from mlagents.trainers.settings import RunOptions
from mlagents_envs.environment import UnityEnvironment
from mlagents_envs.side_channel.engine_configuration_channel import EngineConfigurationChannel
from mlagents_envs.side_channel.environment_parameters_channel import EnvironmentParametersChannel
from .trainer import ArenaPPOTrainer, BRANCHES, OBSERVATIONS, SCHEMA, validate_spec


def fingerprint(policy):
    digest = hashlib.sha256()
    for parameter in policy.actor.parameters():
        digest.update(parameter.detach().cpu().numpy().tobytes())
    return digest.hexdigest()


def validate_observations(observations):
    if observations.shape[1:] != (OBSERVATIONS,) or not np.isfinite(observations).all():
        raise ValueError("Unity supplied invalid observations")
    nonnegative = observations[:, [*range(7), 10, 11, 12, 13, 16, 17, 18, 19, 20]]
    if np.any(nonnegative < 0) or np.any(nonnegative > 1) or np.any(np.abs(observations[:, [7, 8, 9, 14, 15]]) > 1):
        raise ValueError("Unity observations are outside the agreed normalized ranges")
    hidden = observations[:, 6] == 0
    if np.any(observations[hidden, 7:10] != 0):
        raise ValueError("An unseen target position leaked into policy observations")

    if np.any(observations[observations[:, 13] == 0, 14:] != 0):
        raise ValueError("Disabled zone observations must be zero")
    if not np.isin(observations[:, 20], [0.0, 1.0]).all():
        raise ValueError("Zone outside observation must be binary")


def completed_terminals(terminal):
    rewards = terminal.reward[~terminal.interrupted]
    if not np.isin(rewards, [-1.0, 0.0, 1.0]).all():
        raise AssertionError("Self-play terminal rewards must encode only win/draw/loss")
    return len(rewards)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--env", required=True, help="Unity player or Editor (use the .app path on macOS)")
    parser.add_argument("--project", type=Path, help="Project root when launching the Editor")
    parser.add_argument("--config", type=Path, default=Path(__file__).resolve().parents[2] / "Data/duel-ppo.yaml")
    parser.add_argument("--stage", choices=("Combat", "Search", "Final", "Capture", "Curriculum:Combat",
                        "Curriculum:CaptureFlat", "Curriculum:CaptureMap", "Curriculum:Search", "Curriculum:Zone"), default="Search")
    parser.add_argument("--rounds", type=int, default=2)
    parser.add_argument("--max-decisions", type=int, default=15000)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--port", type=int, default=5105)
    args = parser.parse_args()
    if args.rounds < 1 or args.max_decisions < 1:
        parser.error("rounds and max-decisions must be positive")
    output = (args.output or Path(tempfile.mkdtemp(prefix="arena-preflight-"))).resolve()
    output.mkdir(parents=True, exist_ok=True)
    register_trainer_plugins()
    raw_config = yaml.safe_load(args.config.read_text())
    options = RunOptions.from_dict(raw_config)
    config = options.behaviors["DuelPPO"]
    run_id = "preflight-" + datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
    revision = "unspecified"
    if args.project:
        revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=args.project, text=True).strip()
        if subprocess.check_output(["git", "status", "--porcelain"], cwd=args.project):
            revision += "-dirty"
    extra = ["--arena-python", f"--arena-stage={args.stage}", f"--arena-seed={args.seed}", f"--arena-run-id={run_id}",
             f"--arena-results={output}", f"--arena-code-revision={revision}",
             "-logFile", str(output / "unity.log")]
    if args.project:
        extra += ["-projectPath", str(args.project.resolve()), "-executeMethod",
                  "Reinforce.LearningIntegration.Editor.OutdoorArenaLearningEditor.OpenPythonEnvironment"]
    channel = EngineConfigurationChannel()
    channel.set_configuration_parameters(time_scale=50, target_frame_rate=-1)
    parameters = EnvironmentParametersChannel()
    parameters.set_float_parameter("curriculum_stage", raw_config.get("environment_parameters", {}).get("curriculum_stage", -1))
    environment = UnityEnvironment(file_name=args.env, seed=args.seed, no_graphics=True,
                                   base_port=args.port, timeout_wait=120, side_channels=[channel, parameters], additional_args=extra)
    policies, before = {}, {}
    capture_stage = args.stage in {"Capture", "Curriculum:CaptureFlat", "Curriculum:CaptureMap"}
    expected_teams = {0} if capture_stage else {0, 1}
    completed = {team: 0 for team in expected_teams}
    interrupted = 0
    teams = set()
    seen_crouch = seen_movement = False
    try:
        environment.reset()
        for decisions in range(args.max_decisions):
            for name, spec in environment.behavior_specs.items():
                validate_spec(spec)
                identifiers = BehaviorIdentifiers.from_name_behavior_id(name)
                if identifiers.team_id not in completed:
                    raise AssertionError(f"Unexpected self-play team: {identifiers.team_id}")
                teams.add(identifiers.team_id)
                if name not in policies:
                    trainer = ArenaPPOTrainer("DuelPPO", 10, config, False, False, args.seed, str(output / "model-check"))
                    policies[name] = trainer.create_policy(identifiers, spec)
                    before[name] = fingerprint(policies[name])
                decision, terminal = environment.get_steps(name)
                validate_observations(decision.obs[0])
                seen_crouch |= bool(np.any(decision.obs[0][:, 10] > 0))
                seen_movement |= bool(np.any(decision.obs[0][:, 1] > 0.001))
                completed[identifiers.team_id] += completed_terminals(terminal)
                interrupted += int(np.count_nonzero(terminal.interrupted))
                if len(decision):
                    action = policies[name].get_action(decision).action
                    if np.any(action.discrete < 0) or np.any(action.discrete >= np.asarray(BRANCHES)):
                        raise AssertionError("Policy emitted an invalid action")
                    environment.set_actions(name, action)
            if min(completed.values()) >= args.rounds:
                break
            environment.step()
        else:
            raise RuntimeError("Preflight budget ended before enough rounds completed")
        if teams != expected_teams:
            raise AssertionError(f"Expected Team IDs {expected_teams}, got {teams}")
        if not seen_movement or (not capture_stage and not seen_crouch):
            raise AssertionError("No actual crouching or movement was observed after policy actions")
        for name, policy in policies.items():
            if fingerprint(policy) != before[name]:
                raise AssertionError("Model parameters changed during non-training preflight")
        result = dict(schema=SCHEMA, seed=args.seed, decision_batches=decisions + 1,
                      terminal_agents=sum(completed.values()), completed_by_team=completed,
                      interrupted_agents=interrupted, teams=sorted(teams), optimizer_updates=0, weights_unchanged=True,
                      crouch_observed=seen_crouch, movement_observed=seen_movement)
        (output / "preflight.json").write_text(json.dumps(result, indent=2))
        print(json.dumps(result, indent=2))
        print(f"Validation output: {output}")
    finally:
        environment.close()


if __name__ == "__main__":
    main()
