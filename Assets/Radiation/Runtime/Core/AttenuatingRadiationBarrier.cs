using UnityEngine;

namespace RadiationSimulation
{
    [RequireComponent(typeof(Collider))]
    public sealed class AttenuatingRadiationBarrier : MonoBehaviour, IRadiationInteraction, IInspectable
    {
        [Tooltip("Полностью блокирует радиацию вместо ослабления.")]
        public bool opaque;

        [Min(0f)]
        public float density = 1f;

        [Min(0f)]
        public float attenuationCoefficient = 1f;

        [Tooltip("Optional thickness along the hit normal. If zero, the collider's actual entry/exit thickness is used.")]
        [Min(0f)]
        public float normalThickness;

        private void OnEnable() => RadiationParticleSimulation.RegisterBarrier(this);
        private void OnDisable() => RadiationParticleSimulation.UnregisterBarrier(this);

        public RadiationInteractionResult ProcessRadiation(RadiationParticle particle, RaycastHit hit)
        {
            if (opaque)
            {
                return RadiationInteractionResult.Blocked;
            }

            float thickness = normalThickness > 0f
                ? normalThickness / Mathf.Max(.05f, Mathf.Abs(Vector3.Dot(particle.Velocity.normalized, hit.normal)))
                : EstimateThickness(particle, hit);
            float transmission = GetTransmission(thickness);

            return new RadiationInteractionResult(
                transmission,
                1f,
                false,
                transmission <= 0.000001f);
        }

        private float EstimateThickness(RadiationParticle particle, RaycastHit hit)
        {
            Vector3 direction = particle.Velocity.sqrMagnitude > 0.000001f
                ? particle.Velocity.normalized
                : -hit.normal;
            return RadiationGeometry.ChordLength(hit.collider, RadiationGeometry.EntryPoint(particle, hit), direction);
        }

        public float GetTransmission(float pathLength)
        {
            return RadiationMath.Transmission(attenuationCoefficient, density, pathLength);
        }

        public string InspectorTitle => opaque ? "Глухая преграда" : "Ослабляющая преграда";
        public string InspectorSummary => opaque ? "Полная блокировка" : $"Плотность {density:0.00} · μ {attenuationCoefficient:0.00}";
        public int InspectorOrder => 4;
        public InspectableRole SelectionRole => InspectableRole.ModelPart;
        public bool CanBeSelected => true;
        public void DescribeProperties(System.Collections.Generic.List<InspectField> fields)
        {
            fields.Add(InspectField.Slider(1, "Плотность", density, 0f, 10f, "0.00", ""));
            fields.Add(InspectField.Slider(2, "Коэффициент ослабления", attenuationCoefficient, 0f, 10f, "0.00", ""));
            fields.Add(InspectField.Slider(3, "Толщина по нормали", normalThickness, 0f, 10f, "0.00", "0: измеряется по коллайдеру."));
            fields.Add(InspectField.Toggle(4, "Полная блокировка", opaque, ""));
        }
        public void ApplyProperties(in InspectData data)
        {
            switch (data.PropertyId)
            {
                case 1: density = Mathf.Max(0f, data.Value); break;
                case 2: attenuationCoefficient = Mathf.Max(0f, data.Value); break;
                case 3: normalThickness = Mathf.Max(0f, data.Value); break;
                case 4: opaque = data.AsBool; break;
            }
        }
    }
}
