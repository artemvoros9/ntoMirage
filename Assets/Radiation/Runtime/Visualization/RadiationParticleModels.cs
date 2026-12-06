using UnityEngine;

namespace RadiationSimulation
{
    
    [CreateAssetMenu(menuName = "Radiation/Particle Models")]
    public sealed class RadiationParticleModels : ScriptableObject
    {
        public Mesh alpha;
        public Mesh beta;

        public Mesh For(RadiationParticleType type) =>
            type == RadiationParticleType.Beta ? beta : type == RadiationParticleType.Alpha ? alpha : null;
    }
}
