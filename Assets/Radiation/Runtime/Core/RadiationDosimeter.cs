using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>Accumulated dose receiver. Dose is added only by particle intersections.</summary>
    [RequireComponent(typeof(Collider))]
    public sealed class RadiationDosimeter : MonoBehaviour, IRadiationVolume, IInspectable, ISelectionAware
    {
        [SerializeField, Min(0.0001f)] private float doseToRed = 10f;
        [SerializeField] private bool selectable = true;
        private float dose;
        public event System.Action<RadiationDosimeter, bool> SelectionChanged;
        public float Dose => dose;
        public float DoseToRed => doseToRed;
        public bool Selectable => selectable;
        public void Configure(float newDoseToRed, bool newSelectable = true)
        {
            doseToRed = Mathf.Max(.0001f, newDoseToRed);
            selectable = newSelectable;
        }

        public void ResetDose()
        {
            dose = 0f;
        }
        public void RegisterIntersection(RadiationParticle particle, float pathLength)
        {
            if (particle == null || pathLength <= 0f)
            {
                return;
            }
            dose += RadiationMath.DoseIncrement(
                particle.Intensity,
                pathLength,
                particle.Velocity.magnitude);
        }
        public void ProcessVolume(RadiationParticle particle, float pathLength) => RegisterIntersection(particle, pathLength);
        public float GetSpeedMultiplier(RadiationParticle particle) => 1f;

        // Регистрация в реестре объёмов: пока объёмов нет, ядро не тратит
        // OverlapCapsule на каждом подшаге каждой частицы.
        private void OnEnable() => RadiationVolumeRegistry.Register(this);
        private void OnDisable() => RadiationVolumeRegistry.Unregister(this);

        public string InspectorTitle => "Дозиметр";
        public string InspectorSummary => $"Доза {dose:0.00} / {doseToRed:0.00}";
        public int InspectorOrder => 2;
        public InspectableRole SelectionRole => InspectableRole.Standalone;
        public bool CanBeSelected => selectable;
        public void OnSelectionChanged(bool selected) => SelectionChanged?.Invoke(this, selected);
        public void DescribeProperties(System.Collections.Generic.List<InspectField> fields)
        {
            fields.Add(InspectField.Info(InspectorSummary));
            fields.Add(InspectField.Slider(1, "Порог покраснения", doseToRed, .0001f, 100f, "0.0000", ""));
            fields.Add(InspectField.Toggle(2, "Доступен для выбора", selectable, ""));
            fields.Add(InspectField.Button(3, "Сбросить дозу"));
        }
        public void ApplyProperties(in InspectData data)
        {
            if (data.PropertyId == 1) Configure(data.Value, selectable);
            if (data.PropertyId == 2) selectable = data.AsBool;
            if (data.PropertyId == 3) ResetDose();
        }
        private void OnValidate()
        {
            doseToRed = Mathf.Max(.0001f, doseToRed);
        }
    }
}
