using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>Reusable full-stop radiation barrier. Attach to any collider-backed object.</summary>
    [RequireComponent(typeof(Collider))]
    public sealed class OpaqueRadiationBarrier : MonoBehaviour, IRadiationInteraction, IInspectable
    {
        public RadiationInteractionResult ProcessRadiation(RadiationParticle particle, RaycastHit hit) =>
            RadiationInteractionResult.Blocked;

        public string InspectorTitle => "Глухая преграда";
        public string InspectorSummary => "Полная блокировка радиации";
        public int InspectorOrder => 4;
        public InspectableRole SelectionRole => InspectableRole.ModelPart;
        public bool CanBeSelected => true;
        public void DescribeProperties(System.Collections.Generic.List<InspectField> fields) { }
        public void ApplyProperties(in InspectData data) { }
    }
}
