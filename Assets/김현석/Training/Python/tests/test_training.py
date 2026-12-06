from pathlib import Path
import numpy as np
import pytest
import torch
from torch import nn
import yaml
from mlagents.plugins.trainer_type import register_trainer_plugins
from mlagents.trainers.behavior_id_utils import BehaviorIdentifiers
from mlagents.trainers.settings import RunOptions
from mlagents.trainers.torch_entities.layers import LinearEncoder, Swish
from mlagents_envs.base_env import ActionSpec, BehaviorSpec, ObservationSpec, DimensionProperty, ObservationType, DecisionSteps
from reinforce_arena.trainer import ArenaPPOTrainer, validate_spec
from reinforce_arena.preflight import completed_terminals, fingerprint, validate_observations
from reinforce_arena.report import summarize


def specification(size=21):
    obs = ObservationSpec((size,), (DimensionProperty.NONE,), ObservationType.DEFAULT, "state")
    return BehaviorSpec([obs], ActionSpec.create_discrete((5, 3, 2, 3)))


def test_registered_model_and_critic_use_two_relu_layers_without_updates(tmp_path):
    types, _ = register_trainer_plugins()
    assert types["arena_ppo"] is ArenaPPOTrainer
    config_path = Path(__file__).resolve().parents[2] / "Data/duel-ppo.yaml"
    options = RunOptions.from_dict(yaml.safe_load(config_path.read_text()))
    settings = options.behaviors["DuelPPO"]
    assert settings.self_play is not None
    trainer = ArenaPPOTrainer("DuelPPO", 10, settings, False, False, 42, str(tmp_path))
    spec = specification()
    policy = trainer.create_policy(BehaviorIdentifiers.from_name_behavior_id("DuelPPO?team=0"), spec)
    trainer.policy = policy
    optimizer = trainer.create_optimizer()
    for model in (policy.actor, optimizer.critic):
        assert not any(isinstance(m, Swish) for m in model.modules())
        encoders = [m for m in model.modules() if isinstance(m, LinearEncoder)]
        assert len(encoders) == 1
        layers = list(encoders[0].seq_layers.children())
        assert [type(x) for x in layers] == [nn.Linear, nn.ReLU, nn.Linear, nn.ReLU]
        assert [(x.in_features, x.out_features) for x in layers if isinstance(x, nn.Linear)] == [(21, 128), (128, 128)]
    before = fingerprint(policy)
    steps = DecisionSteps(obs=[np.zeros((2, 21), dtype=np.float32)], reward=np.zeros(2, dtype=np.float32),
                          agent_id=np.array([1, 2]), action_mask=None, group_id=np.zeros(2, dtype=np.int32),
                          group_reward=np.zeros(2, dtype=np.float32))
    actions = policy.get_action(steps).action.discrete
    assert actions.shape == (2, 4)
    assert np.all(actions >= 0) and np.all(actions < np.array([5, 3, 2, 3]))
    assert fingerprint(policy) == before
    assert not optimizer.optimizer.state  # No Adam update was performed.
    from mlagents.trainers.torch_entities.model_serialization import ModelSerializer
    import onnx
    ModelSerializer(policy).export_policy_model(str(tmp_path / "untrained-model"))
    model = onnx.load(tmp_path / "untrained-model.onnx")
    onnx.checker.check_model(model)
    observation = next(value for value in model.graph.input if value.name == "obs_0")
    assert observation.type.tensor_type.shape.dim[1].dim_value == 21
    assert any(node.op_type == "Relu" for node in model.graph.node)
    assert "discrete_actions" in {output.name for output in model.graph.output}


def test_preflight_distinguishes_draws_from_interrupted_terminals():
    from mlagents_envs.base_env import TerminalSteps
    terminal = TerminalSteps.empty(specification())
    terminal.interrupted = np.array([False, True])
    terminal.reward = np.array([0.0, 0.0])
    assert completed_terminals(terminal) == 1
    terminal.reward[0] = 0.5
    with pytest.raises(AssertionError):
        completed_terminals(terminal)


def test_capture_rejects_opponent_team_before_constructing_a_policy():
    from types import SimpleNamespace
    trainer = SimpleNamespace(trainer_settings=SimpleNamespace(self_play=None))
    opponent = BehaviorIdentifiers.from_name_behavior_id("DuelPPO?team=1")
    with pytest.raises(ValueError, match="only Team 0"):
        ArenaPPOTrainer.create_policy(trainer, opponent, specification())


def test_schema_and_hidden_information_are_rejected():
    validate_spec(specification())
    for size in (13, 20):
        with pytest.raises(ValueError):
            validate_spec(specification(size))
        with pytest.raises(ValueError):
            validate_observations(np.zeros((1, size), dtype=np.float32))
    observations = np.zeros((2, 21), dtype=np.float32)
    validate_observations(observations)
    observations[0, 7] = 0.5
    with pytest.raises(ValueError):
        validate_observations(observations)
    observations[0, 7] = 0
    observations[0, 12] = np.nan
    with pytest.raises(ValueError):
        validate_observations(observations)


def test_aggregation_excludes_aborts_and_uses_na_for_no_engagement():
    players = [dict(actorId=i, survivalSeconds=20, damageDealt=0, damageReceived=0,
                    engagements=0, coverEngagements=0, firstEngagementSeconds=-1) for i in (1, 2)]
    round_ = dict(runId="test", sessionId="one", episodeId=1, outcome="Draw", players=players)
    aborted = dict(round_, episodeId=2, outcome="Aborted")
    result = summarize([round_, aborted])
    assert result["aborted_rounds"] == 1
    assert result["by_actor"]["1"]["rounds"] == 1
    assert result["by_actor"]["1"]["cover_engagement_ratio"] is None
    assert result["by_actor"]["1"]["median_first_engagement_seconds"] is None
    with pytest.raises(ValueError):
        summarize([round_, round_])


def test_zone_observations_validate_signed_direction_and_disabled_values():
    observations = np.zeros((1, 21), dtype=np.float32)
    observations[0, 13:] = [1, -0.5, 0.25, 0.8, 0.6, 0.4, 1, 0]
    validate_observations(observations)
    observations[0, 13] = 0
    with pytest.raises(ValueError):
        validate_observations(observations)
    observations[0, 13] = 1
    observations[0, 16] = -0.1
    with pytest.raises(ValueError):
        validate_observations(observations)


def test_zone_outside_flag_is_binary_and_cleared_when_disabled():
    observations = np.zeros((1, 21), dtype=np.float32)
    observations[0, 13] = 1
    for value in (0, 1):
        observations[0, 20] = value
        validate_observations(observations)
    for value in (-1, 0.5, 2, np.nan):
        observations[0, 20] = value
        with pytest.raises(ValueError):
            validate_observations(observations)
    observations[0, 13] = 0
    observations[0, 20] = 1
    with pytest.raises(ValueError):
        validate_observations(observations)
    observations[0, 20] = 0
    validate_observations(observations)
