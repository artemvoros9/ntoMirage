using System.Collections.Generic;
using UnityEngine;

namespace RadiationSimulation
{
    
    public readonly struct RadiationInteractionResult
    {
        
        public readonly float IntensityMultiplier;
        
        public readonly float SpeedMultiplier;
        
        public readonly bool Reflected;
        
        public readonly bool DestroyParticle;

        public RadiationInteractionResult(float intensityMultiplier, float speedMultiplier, bool reflected, bool destroyParticle)
        {
            IntensityMultiplier = intensityMultiplier;
            SpeedMultiplier = speedMultiplier;
            Reflected = reflected;
            DestroyParticle = destroyParticle;
        }

        public static RadiationInteractionResult Blocked => new RadiationInteractionResult(0f, 0f, false, true);
        public static RadiationInteractionResult PassThrough => new RadiationInteractionResult(1f, 1f, false, false);
    }

    
    
    
    
    
    
    public interface IRadiationInteraction
    {
        RadiationInteractionResult ProcessRadiation(RadiationParticle particle, RaycastHit hit);
    }

    
    
    
    
    
    public interface IRadiationVolume
    {
        void ProcessVolume(RadiationParticle particle, float pathLength);

        
        float GetSpeedMultiplier(RadiationParticle particle);
    }

    
    
    
    
    
    
    
    
    public static class RadiationVolumeRegistry
    {
        private static readonly HashSet<IRadiationVolume> Volumes = new();

        public static int ActiveCount => Volumes.Count;
        public static bool HasVolumes => Volumes.Count > 0;

        public static void Register(IRadiationVolume volume)
        {
            if (volume != null) Volumes.Add(volume);
        }

        public static void Unregister(IRadiationVolume volume)
        {
            if (volume != null) Volumes.Remove(volume);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => Volumes.Clear();
    }

    
    public static class RadiationGeometry
    {
        
        
        
        
        
        public static float ChordLength(Collider collider, Vector3 entryPoint, Vector3 direction)
        {
            if (collider == null || direction.sqrMagnitude < 1e-10f) return 0f;
            direction.Normalize();
            float reach = collider.bounds.size.magnitude + 1f;
            var back = new Ray(entryPoint + direction * reach, -direction);
            return collider.Raycast(back, out RaycastHit exit, reach) ? Mathf.Max(0f, reach - exit.distance) : 0f;
        }

        
        public static Vector3 EntryPoint(RadiationParticle particle, RaycastHit hit) =>
            hit.distance <= 0f && hit.point == Vector3.zero && particle != null ? particle.Position : hit.point;
    }
}
