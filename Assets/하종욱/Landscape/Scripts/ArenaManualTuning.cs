using UnityEngine;

namespace ReinProject.Landscape
{
    internal sealed class ArenaManualTuning
    {
        private const int RowCount = 6;
        private readonly ArenaManualMovement _movementDefaults;
        private readonly ArenaManualWeapon.Tuning _weaponDefaults;
        private ArenaManualWeapon.Tuning _weapon;
        private float _walkingSpeed;
        private int _row;

        internal ArenaManualTuning(ArenaManualWeapon template)
        {
            _movementDefaults = template.GetComponent<ArenaManualMovement>();
            _weaponDefaults = template.ReadTuning();
            RestoreDefaults();
        }

        internal void RestoreDefaults()
        {
            _walkingSpeed = _movementDefaults.WalkSpeed;
            _weapon = _weaponDefaults;
        }

        internal void Select(int direction) => _row = (_row + direction + RowCount) % RowCount;

        internal void Adjust(int direction, bool largeStep)
        {
            float step = direction * (largeStep ? 5f : 1f);
            switch (_row)
            {
                case 0: _walkingSpeed = Mathf.Clamp(_walkingSpeed + .5f * step, .5f, 24f); break;
                case 1: _weapon.Range = Mathf.Clamp(_weapon.Range + 5f * step, 5f, 250f); break;
                case 2: _weapon.Accuracy = Mathf.Clamp01(_weapon.Accuracy + .01f * step); break;
                case 3: _weapon.BodyDamage = Mathf.Clamp(_weapon.BodyDamage + step, 0f, 200f); break;
                case 4: _weapon.HeadDamage = Mathf.Clamp(_weapon.HeadDamage + step, 0f, 200f); break;
                case 5: _weapon.HorizontalFov = Mathf.Clamp(_weapon.HorizontalFov + 5f * step, 5f, 360f); break;
            }
        }

        internal void Apply(ArenaManualMovement movement, ArenaManualWeapon weapon)
        {
            movement.SpeedMultiplier = _walkingSpeed / Mathf.Max(.01f, _movementDefaults.WalkSpeed);
            weapon.ApplyTuning(_weapon);
        }

        internal void Draw()
        {
            float ratio = _walkingSpeed / Mathf.Max(.01f, _movementDefaults.WalkSpeed);
            string text = "F8 수동 테스트 설정\n\n" +
                Row(0, "이동속도", $"{_walkingSpeed:0.0} m/s") +
                $"    질주 {_movementDefaults.SprintSpeed * ratio:0.0} · 앉기 {_movementDefaults.CrouchSpeed * ratio:0.0} m/s\n" +
                Row(1, "사거리", $"{_weapon.Range:0} m") +
                Row(2, "명중 확률", $"{_weapon.Accuracy:P0}") +
                Row(3, "몸통 피해", $"{_weapon.BodyDamage:0}") +
                Row(4, "머리 피해", $"{_weapon.HeadDamage:0}") +
                Row(5, "수평 시야각", $"{_weapon.HorizontalFov:0}°") +
                "\n↑↓ 선택 · ←→ 조절 · Shift 큰 단위\nHome 기본값 · F9 닫기";
            ArenaManualOverlay.Draw(text, 350f);
        }

        private string Row(int index, string label, string value)
        {
            return (_row == index ? "▶ " : "    ") + $"{label}   {value}\n";
        }
    }
}
