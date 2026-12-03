using System;
using Reinforcement.Shooting;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReinProject.Landscape
{
    [Serializable]
    public struct MagneticZonePhase
    {
        [Min(1)] public int shrinkSeconds;
        [Min(0)] public int waitSeconds;
    }

    /// <summary>
    /// 원형 자기장 시스템.
    /// 각 페이즈마다 축소 후 대기를 번갈아 거치며 반지름이 줄어들고,
    /// 자기장 바깥에 있는 전투원(ShotActor)에게 일정 시간마다 대미지를 입힙니다.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ArenaMagneticZone : MonoBehaviour
    {
        [Header("자기장 활성화")]
        [SerializeField] private bool _zoneEnabled = true;

        [Header("자기장 중앙 및 반지름")]
        [SerializeField] private Vector3 _zoneCenter = Vector3.zero;
        [SerializeField, Min(1)] private int _initialRadius = 180;
        [SerializeField, Min(0)] private int _finalRadius = 0;

        [Header("페이즈별 설정 (축소 -> 대기 순)")]
        [SerializeField] private MagneticZonePhase[] _phases =
        {
            new MagneticZonePhase { shrinkSeconds = 25, waitSeconds = 30 },
            new MagneticZonePhase { shrinkSeconds = 25, waitSeconds = 30 },
            new MagneticZonePhase { shrinkSeconds = 25, waitSeconds = 30 },
            new MagneticZonePhase { shrinkSeconds = 25, waitSeconds = 0 }
        };

        [Header("자기장 대미지")]
        [SerializeField, Min(0)] private int _damagePerTick = 5;
        [SerializeField, Min(0.1f)] private float _damageIntervalSeconds = 1f;

        [Header("가시화 설정 (파란색 원통)")]
        [SerializeField] private Color _zoneColor = new Color(0.15f, 0.55f, 1f, 0.25f);
        [SerializeField, Min(1f)] private float _visualHeight = 100f;
        [SerializeField] private Material _zoneMaterial;

        private GameObject _visualRoot;
        private Material _runtimeMaterial;
        private float _currentRadius;
        private float _waveStartRadius;
        private float _waveTargetRadius;
        private double _phaseElapsed;
        private double _damageTimer;
        private int _currentPhaseIndex;
        private bool _isShrinking;
        private bool _completedAllWaves;

        public bool ZoneEnabled
        {
            get => _zoneEnabled;
            set
            {
                _zoneEnabled = value;
                UpdateVisual();
            }
        }

        // Learning owns stepping even while it is waiting for Python or has stopped after a failure.
        public bool LearningControlled { get; set; }
        public event Action<int, ShotActor, DamageReceipt> DamageApplied;
        public float InitialRadius => _initialRadius;
        public float TargetRadius => _completedAllWaves ? _currentRadius : _waveTargetRadius;
        public float PhaseDurationSeconds => _completedAllWaves ? 1f : Mathf.Max(1f,
            _isShrinking ? _phases[_currentPhaseIndex].shrinkSeconds : _phases[_currentPhaseIndex].waitSeconds);
        public float PhaseRemainingSeconds => _completedAllWaves ? 0f : Mathf.Max(0f, PhaseDurationSeconds - (float)_phaseElapsed);
        public bool IsOutside(Vector3 position)
        {
            float dx = position.x - _zoneCenter.x, dz = position.z - _zoneCenter.z;
            return _zoneEnabled && dx * dx + dz * dz > _currentRadius * _currentRadius;
        }

        public Vector3 ZoneCenter => _zoneCenter;
        public float CurrentRadius => _currentRadius;
        public int CurrentWaveIndex => _currentPhaseIndex + 1;
        public bool IsShrinking => _isShrinking;
        public bool IsCompleted => _completedAllWaves;

        private void Awake()
        {
            EnsureVisual();
            ResetZone();
        }

        private void OnDestroy()
        {
            if (_runtimeMaterial != null)
            {
                Destroy(_runtimeMaterial);
                _runtimeMaterial = null;
            }
        }

        private void OnValidate()
        {
            _initialRadius = Mathf.Max(1, _initialRadius);
            _finalRadius = Mathf.Clamp(_finalRadius, 0, _initialRadius);
            _damagePerTick = Mathf.Max(0, _damagePerTick);
            _damageIntervalSeconds = Mathf.Max(0.1f, _damageIntervalSeconds);
            _visualHeight = Mathf.Max(1f, _visualHeight);

            if (_phases != null)
            {
                for (int i = 0; i < _phases.Length; i++)
                {
                    _phases[i].shrinkSeconds = Mathf.Max(1, _phases[i].shrinkSeconds);
                    _phases[i].waitSeconds = Mathf.Max(0, _phases[i].waitSeconds);
                }
            }

            if (Application.isPlaying && _visualRoot != null)
            {
                UpdateVisual();
            }
        }

        /// <summary>에피소드 시작/리셋 시 자기장을 1페이즈 초기 반지름으로 초기화합니다.</summary>
        public void ResetZone()
        {
            if (_initialRadius < 1 || _finalRadius < 0 || _finalRadius > _initialRadius || _damagePerTick < 0 ||
                float.IsNaN(_damageIntervalSeconds) || float.IsInfinity(_damageIntervalSeconds) || _damageIntervalSeconds < 0.1f ||
                !float.IsFinite(_zoneCenter.x) || !float.IsFinite(_zoneCenter.y) || !float.IsFinite(_zoneCenter.z))
                throw new InvalidOperationException("Invalid magnetic zone settings.");
            if (_phases != null)
                foreach (var phase in _phases)
                    if (phase.shrinkSeconds < 1 || phase.waitSeconds < 0)
                        throw new InvalidOperationException("Invalid magnetic zone phase duration.");
            _currentPhaseIndex = 0;
            _phaseElapsed = 0f;
            _damageTimer = 0f;
            _currentRadius = _initialRadius;

            if (_phases == null || _phases.Length == 0)
            {
                _completedAllWaves = true;
                _isShrinking = false;
            }
            else
            {
                _completedAllWaves = false;
                _isShrinking = true;
                _waveStartRadius = _initialRadius;
                _waveTargetRadius = ComputePhaseTargetRadius(0);
            }

            UpdateVisual();
        }

        private void FixedUpdate()
        {
            if (!LearningControlled) StepSimulation(Time.fixedDeltaTime, 0, Time.timeAsDouble, null);
        }

        public void StepSimulation(float dt, int episodeId, double time, ShotActor[] actors)
        {
            if (!float.IsFinite(dt) || dt <= 0f || !double.IsFinite(time))
                throw new ArgumentOutOfRangeException(nameof(dt));
            if (LearningControlled && actors == null)
                throw new ArgumentNullException(nameof(actors));
            if (!_zoneEnabled) return;

            // Split at damage ticks so a long step cannot apply earlier damage at the final radius.
            double remaining = dt;
            while (remaining > 0d)
            {
                double part = Math.Min(remaining, _damageIntervalSeconds - _damageTimer);
                AdvanceWave(part);
                _damageTimer += part;
                remaining -= part;
                if (_damageTimer + 0.000001d >= _damageIntervalSeconds)
                {
                    _damageTimer = 0d;
                    ApplyZoneDamage(actors, episodeId, time - remaining);
                }
            }
            UpdateVisual();
        }

        private void AdvanceWave(double dt)
        {
            if (_completedAllWaves) return;
            _phaseElapsed += dt;
            while (!_completedAllWaves)
            {
                MagneticZonePhase phase = _phases[_currentPhaseIndex];
                double duration = _isShrinking ? phase.shrinkSeconds : phase.waitSeconds;
                if (_isShrinking)
                    _currentRadius = Mathf.Lerp(_waveStartRadius, _waveTargetRadius,
                        Mathf.Clamp01((float)(_phaseElapsed / duration)));
                if (_phaseElapsed + 0.000001d < duration) return;
                _phaseElapsed = Math.Max(0d, _phaseElapsed - duration);
                if (_isShrinking)
                {
                    _currentRadius = _waveTargetRadius;
                    _isShrinking = false;
                }
                else AdvanceToNextPhase();
            }
        }

        private void AdvanceToNextPhase()
        {
            if (_currentPhaseIndex + 1 >= _phases.Length)
            {
                _completedAllWaves = true;
                _isShrinking = false;
                return;
            }

            _currentPhaseIndex++;
            _isShrinking = true;
            _waveStartRadius = _currentRadius;
            _waveTargetRadius = ComputePhaseTargetRadius(_currentPhaseIndex);
        }

        private float ComputePhaseTargetRadius(int phaseIndex)
        {
            int count = Mathf.Max(1, _phases.Length);
            float progress = Mathf.Clamp01((float)(phaseIndex + 1) / count);
            return Mathf.Lerp(_initialRadius, _finalRadius, progress);
        }

        private void ApplyZoneDamage(ShotActor[] actors, int episodeId, double time)
        {
            if (_damagePerTick <= 0)
                return;

            // Never damage actors belonging to another arena or an additive scene.
            actors ??= GetComponentsInChildren<ShotActor>(false);
            for (int i = 0; i < actors.Length; i++)
            {
                ShotActor actor = actors[i];
                if (!actor || !actor.Alive || !actor.gameObject.activeInHierarchy)
                    continue;

                Vector3 pos = actor.transform.position;
                if (!IsOutside(pos))
                    continue;

                DamageReceipt receipt = actor.ReceiveDamage(new DamageRequest
                {
                    EpisodeId = episodeId,
                    TargetId = actor.ActorId,
                    Amount = _damagePerTick,
                    Time = time,
                    Point = pos,
                    Region = HitRegion.Body
                });
                if (receipt.Applied > 0f) DamageApplied?.Invoke(episodeId, actor, receipt);
            }
        }

        private void EnsureVisual()
        {
            if (_visualRoot != null)
                return;

            _visualRoot = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            _visualRoot.name = "MagneticZoneVisual";
            _visualRoot.transform.SetParent(transform, false);

            if (_visualRoot.TryGetComponent(out Collider cylinderCollider))
            {
                cylinderCollider.enabled = false;
                Destroy(cylinderCollider);
            }

            if (_visualRoot.TryGetComponent(out MeshRenderer meshRenderer))
            {
                meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
                meshRenderer.sharedMaterial = GetOrCreateZoneMaterial();
            }
        }

        private Material GetOrCreateZoneMaterial()
        {
            if (_zoneMaterial != null)
                return _zoneMaterial;

            if (_runtimeMaterial != null)
                return _runtimeMaterial;

            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null)
                shader = Shader.Find("Sprites/Default");
            if (shader == null)
                shader = Shader.Find("Standard");

            _runtimeMaterial = new Material(shader)
            {
                name = "MagneticZone_Blue_Runtime",
                renderQueue = (int)RenderQueue.Transparent
            };

            if (_runtimeMaterial.HasProperty("_BaseColor"))
                _runtimeMaterial.SetColor("_BaseColor", _zoneColor);
            if (_runtimeMaterial.HasProperty("_Color"))
                _runtimeMaterial.SetColor("_Color", _zoneColor);

            if (_runtimeMaterial.HasProperty("_Surface"))
                _runtimeMaterial.SetFloat("_Surface", 1f);
            if (_runtimeMaterial.HasProperty("_Blend"))
                _runtimeMaterial.SetFloat("_Blend", 0f);
            if (_runtimeMaterial.HasProperty("_SrcBlend"))
                _runtimeMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (_runtimeMaterial.HasProperty("_DstBlend"))
                _runtimeMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (_runtimeMaterial.HasProperty("_ZWrite"))
                _runtimeMaterial.SetFloat("_ZWrite", 0f);
            if (_runtimeMaterial.HasProperty("_Cull"))
                _runtimeMaterial.SetFloat("_Cull", (float)CullMode.Off);

            _runtimeMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            return _runtimeMaterial;
        }

        private void UpdateVisual()
        {
            if (_visualRoot == null)
                return;

            bool shouldShow = _zoneEnabled && _currentRadius > 0.001f;
            if (_visualRoot.activeSelf != shouldShow)
                _visualRoot.SetActive(shouldShow);

            if (!shouldShow)
                return;

            _visualRoot.transform.position = _zoneCenter;
            float diameter = _currentRadius * 2f;
            float scaleY = _visualHeight * 0.5f;
            _visualRoot.transform.localScale = new Vector3(diameter, scaleY, diameter);
        }

        private void OnDrawGizmos()
        {
            if (!_zoneEnabled)
                return;

            Gizmos.color = new Color(_zoneColor.r, _zoneColor.g, _zoneColor.b, 0.75f);
            float radius = Application.isPlaying ? _currentRadius : _initialRadius;
            DrawWireCylinder(_zoneCenter, radius, _visualHeight);
        }

        private static void DrawWireCylinder(Vector3 center, float radius, float height)
        {
            const int segments = 48;
            float halfHeight = height * 0.5f;
            float step = Mathf.PI * 2f / segments;

            Vector3 prevBottom = center + new Vector3(radius, -halfHeight, 0f);
            Vector3 prevTop = center + new Vector3(radius, halfHeight, 0f);

            for (int i = 1; i <= segments; i++)
            {
                float angle = step * i;
                float x = Mathf.Cos(angle) * radius;
                float z = Mathf.Sin(angle) * radius;

                Vector3 nextBottom = center + new Vector3(x, -halfHeight, z);
                Vector3 nextTop = center + new Vector3(x, halfHeight, z);

                Gizmos.DrawLine(prevBottom, nextBottom);
                Gizmos.DrawLine(prevTop, nextTop);

                if (i % 12 == 0)
                    Gizmos.DrawLine(nextBottom, nextTop);

                prevBottom = nextBottom;
                prevTop = nextTop;
            }
        }
    }
}
