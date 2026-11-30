using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>Свинцовая преграда: полностью поглощает гамма-кванты.</summary>
    [RequireComponent(typeof(Collider))]
    public sealed class GammaLeadRadiationBarrier : MonoBehaviour, IRadiationInteraction, IInspectable
    {
        public RadiationInteractionResult ProcessRadiation(RadiationParticle particle, RaycastHit hit) =>
            particle != null && particle.ParticleType == RadiationParticleType.Gamma
                ? RadiationInteractionResult.Blocked
                : RadiationInteractionResult.PassThrough;

        public string InspectorTitle => "Свинцовая защита";
        public string InspectorSummary => "Поглощает гамма-излучение";
        public int InspectorOrder => 4;
        public InspectableRole SelectionRole => InspectableRole.ModelPart;
        public bool CanBeSelected => true;
        public void DescribeProperties(System.Collections.Generic.List<InspectField> fields) { }
        public void ApplyProperties(in InspectData data) { }
    }
}
