using UnityEngine;

namespace RadiationSimulation
{
    [RequireComponent(typeof(Collider))]
    public sealed class RadiationMirror : MonoBehaviour, IRadiationInteraction, IInspectable
    {
        [Range(0f, 1f)]
        public float reflectivity = 1f;

        public RadiationInteractionResult ProcessRadiation(RadiationParticle particle, RaycastHit hit)
        {
            return new RadiationInteractionResult(
                Mathf.Clamp01(reflectivity),
                1f,
                true,
                reflectivity <= 0.0001f);
        }

        public string InspectorTitle => "Зеркало";
        public string InspectorSummary => $"Отражение {reflectivity:P0}";
        public int InspectorOrder => 5;
        public InspectableRole SelectionRole => InspectableRole.ModelPart;
        public bool CanBeSelected => true;
        public void DescribeProperties(System.Collections.Generic.List<InspectField> fields) =>
            fields.Add(InspectField.Slider(1, "Коэффициент отражения", reflectivity, 0f, 1f, "0.00", ""));
        public void ApplyProperties(in InspectData data)
        {
            if (data.PropertyId == 1) reflectivity = Mathf.Clamp01(data.Value);
        }
    }
}
