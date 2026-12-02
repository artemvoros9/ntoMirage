using UnityEngine;

namespace RadiationSimulation
{
    [RequireComponent(typeof(Collider))]
    public sealed class CriticalRadiationObject : MonoBehaviour, IRadiationVolume, IInspectable, IEmitterHost
    {
        [SerializeField, Min(.0001f)]
        private float criticalDose = 5f;

        [SerializeField, Min(0f)]
        private float dosePerIntensitySecond = 1f;

        [SerializeField]
        private RadiationSource activatedSource;

        [SerializeField, Min(0f)]
        private float activatedEmissionRate = 25f;

        [SerializeField, Min(0f)]
        private float activatedIntensity = 2f;

        [SerializeField]
        private bool destroyIncomingParticles;

        private float accumulatedDose;
        private Collider ownCollider;

        public float AccumulatedDose => accumulatedDose;
        public float CriticalDose => criticalDose;
        public bool IsActivated => activatedSource != null && activatedSource.isActiveAndEnabled;
        public RadiationSource ActivatedSource => activatedSource;
        public float ActivatedEmissionRate => activatedEmissionRate;
        public float ActivatedIntensity => activatedIntensity;
        public float DosePerIntensitySecond => dosePerIntensitySecond;

        public bool DestroyIncomingParticles
        {
            get => destroyIncomingParticles;
            set => destroyIncomingParticles = value;
        }

        public void SyncActivatedSourceFrom(RadiationSource emitter)
        {
            if (emitter == null || activatedSource == null)
            {
                return;
            }

            activatedSource.CopyConfigurationFrom(emitter);
            activatedSource.SetEmission(activatedEmissionRate, activatedIntensity, RadiationFlowShape.Omnidirectional);

            if (!IsActivated)
            {
                activatedSource.gameObject.SetActive(false);
            }
        }

        public void Configure(RadiationSource source, float threshold, float rate, float intensity)
        {
            activatedSource = source;
            criticalDose = Mathf.Max(.0001f, threshold);
            activatedEmissionRate = Mathf.Max(0, rate);
            activatedIntensity = Mathf.Max(0, intensity);

            if (activatedSource != null)
            {
                activatedSource.gameObject.SetActive(false);
            }
        }

        public void ConfigureAdvanced(
            float threshold,
            float doseRate,
            float emissionRate,
            float intensity,
            bool destroyParticles)
        {
            criticalDose = Mathf.Max(.0001f, threshold);
            dosePerIntensitySecond = Mathf.Max(0f, doseRate);
            activatedEmissionRate = Mathf.Max(0f, emissionRate);
            activatedIntensity = Mathf.Max(0f, intensity);
            destroyIncomingParticles = destroyParticles;
        }

        public void ResetAccumulatedDose()
        {
            accumulatedDose = 0f;
        }

        private void Awake()
        {
            ownCollider = GetComponent<Collider>();

            if (ownCollider != null)
            {
                ownCollider.enabled = true;
            }

            if (activatedSource != null)
            {
                activatedSource.gameObject.SetActive(false);
            }
        }

        public void ProcessVolume(RadiationParticle particle, float pathLength)
        {
            if (particle.Source == activatedSource) return;
            if (!IsActivated)
            {
                accumulatedDose += RadiationMath.DoseIncrement(
                    particle.Intensity,
                    pathLength,
                    particle.Velocity.magnitude) * dosePerIntensitySecond;

                if (accumulatedDose >= criticalDose)
                {
                    Activate(particle.Source);
                }
            }

            if (destroyIncomingParticles) particle.Retire();
        }

        public float GetSpeedMultiplier(RadiationParticle particle) => 1f;

        private void OnEnable() => RadiationVolumeRegistry.Register(this);
        private void OnDisable() => RadiationVolumeRegistry.Unregister(this);

        private void Activate(RadiationSource emitter)
        {
            if (activatedSource == null)
            {
                return;
            }

            if (activatedSource.ParticlePrefab == null) activatedSource.CopyConfigurationFrom(emitter);

            activatedSource.transform.SetParent(transform, false);
            activatedSource.transform.localPosition = Vector3.zero;
            activatedSource.SetEmission(activatedEmissionRate, activatedIntensity, RadiationFlowShape.Omnidirectional);
            activatedSource.gameObject.SetActive(true);
            accumulatedDose = criticalDose;
            RadiationSimulationEvents.RaiseCriticalObjectActivated(this);

            if (ownCollider != null)
            {
                ownCollider.enabled = true;
            }
        }

        public string InspectorTitle => "Критический объект";
        public string InspectorSummary => $"Доза {accumulatedDose:0.00} / {criticalDose:0.00} · {(IsActivated ? "активен" : "ожидание")}";
        public int InspectorOrder => 0;
        public InspectableRole SelectionRole => InspectableRole.Standalone;
        public bool CanBeSelected => true;
        public void DescribeProperties(System.Collections.Generic.List<InspectField> fields)
        {
            fields.Add(InspectField.Info(InspectorSummary));
            fields.Add(InspectField.Slider(1, "Порог срабатывания", criticalDose, .0001f, 100f, "0.0000", ""));
            fields.Add(InspectField.Slider(2, "Доза в секунду на интенсивность", dosePerIntensitySecond, 0f, 20f, "0.00", ""));
            fields.Add(InspectField.Slider(3, "Частиц в секунду после активации", activatedEmissionRate, 0f, 200f, "0.0", ""));
            fields.Add(InspectField.Slider(4, "Интенсивность вторичной эмиссии", activatedIntensity, 0f, 20f, "0.00", ""));
            fields.Add(InspectField.Toggle(5, "Поглощать входящие частицы", destroyIncomingParticles, ""));
            fields.Add(InspectField.Button(6, "Сбросить накопленную дозу"));
        }
        public void ApplyProperties(in InspectData data)
        {
            switch (data.PropertyId)
            {
                case 1: criticalDose = Mathf.Max(.0001f, data.Value); break;
                case 2: dosePerIntensitySecond = Mathf.Max(0f, data.Value); break;
                case 3: activatedEmissionRate = Mathf.Max(0f, data.Value); break;
                case 4: activatedIntensity = Mathf.Max(0f, data.Value); break;
                case 5: destroyIncomingParticles = data.AsBool; break;
                case 6: ResetAccumulatedDose(); break;
            }
            if (IsActivated && (data.PropertyId == 3 || data.PropertyId == 4))
                activatedSource.SetEmission(activatedEmissionRate, activatedIntensity, RadiationFlowShape.Omnidirectional);
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = IsActivated ? Color.red : Color.yellow;
            Gizmos.DrawWireSphere(transform.position, .35f);
        }
    }
}
