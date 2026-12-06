"""Use Unity's PPO and MA-POCA implementations with the agreed ReLU encoders."""
from torch import nn
from mlagents.trainers.ppo.trainer import PPOTrainer
from mlagents.trainers.ppo.optimizer_torch import PPOSettings
from mlagents.trainers.poca.trainer import POCATrainer
from mlagents.trainers.poca.optimizer_torch import POCASettings
from mlagents.trainers.torch_entities.layers import LinearEncoder, Swish

OBSERVATIONS = 21
BRANCHES = (5, 3, 2, 3)
SCHEMA = "duel-v3-21-5323-zone"


def validate_spec(spec):
    if (len(spec.observation_specs) != 1 or spec.observation_specs[0].shape != (OBSERVATIONS,)
            or spec.action_spec.continuous_size != 0
            or tuple(spec.action_spec.discrete_branches) != BRANCHES):
        raise ValueError(f"Expected {SCHEMA}: one vector of {OBSERVATIONS} and discrete branches {BRANCHES}")


def use_relu(module):
    # Replace only hidden encoder activations, preserving action logits and value heads.
    for encoder in module.modules():
        if isinstance(encoder, LinearEncoder):
            for name, child in list(encoder.seq_layers.named_children()):
                if isinstance(child, Swish):
                    setattr(encoder.seq_layers, name, nn.ReLU())


class ArenaPPOTrainer(PPOTrainer):
    @staticmethod
    def get_trainer_name():
        return "arena_ppo"

    def create_policy(self, parsed_behavior_id, behavior_spec):
        validate_spec(behavior_spec)
        if self.trainer_settings.self_play is None and parsed_behavior_id.team_id != 0:
            raise ValueError("Capture without self-play expects only Team 0. Open OutdoorArenaLearning_Capture.")
        network = self.trainer_settings.network_settings
        if network.hidden_units != 128 or network.num_layers != 2 or network.memory is not None:
            raise ValueError("The agreed model is FC128/ReLU/FC128/ReLU without recurrent memory")
        policy = super().create_policy(parsed_behavior_id, behavior_spec)
        use_relu(policy.actor)
        return policy

    def create_optimizer(self):
        optimizer = super().create_optimizer()
        use_relu(optimizer.critic)
        return optimizer


class ArenaPOCATrainer(POCATrainer):
    @staticmethod
    def get_trainer_name():
        return "arena_poca"

    def create_policy(self, parsed_behavior_id, behavior_spec):
        if (len(behavior_spec.observation_specs) != 1
                or behavior_spec.observation_specs[0].shape != (65,)
                or behavior_spec.action_spec.continuous_size != 0
                or tuple(behavior_spec.action_spec.discrete_branches) != (5,)):
            raise ValueError("Expected team-v1-65-5-zone-worker21: vector65, discrete[5]")
        network = self.trainer_settings.network_settings
        if network.hidden_units != 128 or network.num_layers != 2 or network.memory is not None:
            raise ValueError("Team tactics uses FC128/ReLU/FC128/ReLU without memory")
        policy = super().create_policy(parsed_behavior_id, behavior_spec)
        use_relu(policy.actor)
        return policy

    def create_optimizer(self):
        optimizer = super().create_optimizer()
        use_relu(optimizer.critic)
        return optimizer


def register():
    return {"arena_ppo": ArenaPPOTrainer, "arena_poca": ArenaPOCATrainer}, {"arena_ppo": PPOSettings, "arena_poca": POCASettings}
