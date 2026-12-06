using Reinforcement.Shooting;
using UnityEngine;

namespace ReinProject.Landscape
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CapsuleCollider))]
    internal sealed class ArenaManualActor : ShotActor
    {
        [SerializeField] private int _actorId = 3;
        [SerializeField] private int _teamId = 1;
        [SerializeField, Min(1)] private float _maxHealth = 100f;

        public override int ActorId => _actorId;
        public override int TeamId => _teamId;
        public override bool Alive => Health > 0f;
        public float Health { get; private set; }
        public float MaxHealth => _maxHealth;

        private void Awake() => ResetHealth();

        internal void ResetHealth() => Health = _maxHealth;

        internal void SetHitHeight(float height, float radius)
        {
            var shape = Capsule;
            shape.direction = 1;
            shape.radius = radius;
            shape.height = height;
            shape.center = Vector3.up * (height * .5f);
        }

        public override DamageReceipt ReceiveDamage(DamageRequest request)
        {
            if (!Alive)
                return default;
            float damage = Mathf.Clamp(request.Amount, 0f, Health);
            Health -= damage;
            return new DamageReceipt(damage, damage > 0f && !Alive);
        }
    }
}
