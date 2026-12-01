using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>Visual meshes used for alpha and beta radiation particles.</summary>
    [CreateAssetMenu(menuName = "Radiation/Particle Models")]
    public sealed class RadiationParticleModels : ScriptableObject
    {
        public Mesh alpha;
        public Mesh beta;

        public Mesh For(RadiationParticleType type) =>
            type == RadiationParticleType.Beta ? beta : type == RadiationParticleType.Alpha ? alpha : null;
    }
}
