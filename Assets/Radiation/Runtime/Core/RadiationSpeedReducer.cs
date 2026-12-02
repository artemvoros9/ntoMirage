using UnityEngine;

namespace RadiationSimulation
{
    [RequireComponent(typeof(BoxCollider))]
    public sealed class RadiationSpeedReducer : MonoBehaviour, IRadiationVolume, IInspectable
    {
        [Min(0f)]
        public float speedMultiplier = 0.35f;

        [Min(0f)]
        public float intensityLossPerUnit;

        public void ProcessVolume(RadiationParticle particle, float pathLength)
        {
            particle.Attenuate(RadiationMath.Transmission(intensityLossPerUnit, 1f, pathLength));
        }

        public float GetSpeedMultiplier(RadiationParticle particle)
        {
            return Mathf.Clamp(speedMultiplier, .01f, 1f);
        }

        private void OnEnable() => RadiationVolumeRegistry.Register(this);
        private void OnDisable() => RadiationVolumeRegistry.Unregister(this);

        public string InspectorTitle => "Замедлитель";
        public string InspectorSummary => $"Скорость × {speedMultiplier:0.00}";
        public int InspectorOrder => 6;
        public InspectableRole SelectionRole => InspectableRole.Standalone;
        public bool CanBeSelected => true;
        public void DescribeProperties(System.Collections.Generic.List<InspectField> fields)
        {
            fields.Add(InspectField.Slider(1, "Множитель скорости", speedMultiplier, .01f, 1f, "0.00", "Относительная скорость внутри объёма."));
            fields.Add(InspectField.Slider(2, "Ослабление на единицу пути", intensityLossPerUnit, 0f, 2f, "0.00", ""));
        }
        public void ApplyProperties(in InspectData data)
        {
            if (data.PropertyId == 1) speedMultiplier = Mathf.Clamp(data.Value, .01f, 1f);
            if (data.PropertyId == 2) intensityLossPerUnit = Mathf.Max(0f, data.Value);
        }

        private void OnValidate()
        {
            speedMultiplier = Mathf.Clamp(speedMultiplier, .01f, 1f);
            intensityLossPerUnit = Mathf.Max(0f, intensityLossPerUnit);
        }
    }
}
