using System.Collections.Generic;
using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>Ответ объекта на попадание частицы в его поверхность.</summary>
    public readonly struct RadiationInteractionResult
    {
        /// <summary>Множитель накопленного пропускания частицы (0…1).</summary>
        public readonly float IntensityMultiplier;
        /// <summary>Множитель скорости (если нет отражения).</summary>
        public readonly float SpeedMultiplier;
        /// <summary>Отразить скорость относительно нормали попадания.</summary>
        public readonly bool Reflected;
        /// <summary>Уничтожить частицу (поглощение).</summary>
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

    /// <summary>
    /// Поверхностное взаимодействие: вызывается один раз при входе частицы в
    /// твёрдое тело. Если частица не отражена и не уничтожена, ядро проводит её
    /// сквозь тело по хорде (без повторных срабатываний внутри).
    /// Новый тип преграды = новый компонент с этим интерфейсом, ядро не меняется.
    /// </summary>
    public interface IRadiationInteraction
    {
        RadiationInteractionResult ProcessRadiation(RadiationParticle particle, RaycastHit hit);
    }

    /// <summary>
    /// Объёмное взаимодействие (газ, дозиметр): вызывается на каждом шаге с
    /// реальной длиной пути частицы внутри коллайдера. Интенсивность частицы во
    /// время вызова берётся в середине этого отрезка пути.
    /// </summary>
    public interface IRadiationVolume
    {
        void ProcessVolume(RadiationParticle particle, float pathLength);

        /// <summary>Множитель скорости относительно скорости источника; 1 — объём скорость не трогает.</summary>
        float GetSpeedMultiplier(RadiationParticle particle);
    }

    /// <summary>
    ///     Точное число активных компонентов, реализующих <see cref="IRadiationVolume" />.
    ///     Позволяет ядру частиц пропускать дорогой <c>OverlapCapsule</c> на каждом
    ///     подшаге, когда в сцене нет ни одного объёмного коллайдера (дозиметра,
    ///     замедлителя, критического объекта). Компоненты регистрируются в
    ///     <c>OnEnable/OnDisable</c>, поэтому счётчик точен и не зависит от того,
    ///     лежит ли коллайдер на самом компоненте или на дочернем узле.
    /// </summary>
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

    /// <summary>Геометрические запросы без аллокаций, общие для преград и ядра.</summary>
    public static class RadiationGeometry
    {
        /// <summary>
        /// Длина хорды через коллайдер от точки входа вдоль направления. Луч
        /// пускается снаружи навстречу (лучи изнутри не видят выходную грань),
        /// поэтому работает и для Box/Capsule/Sphere, и для выпуклых Mesh.
        /// </summary>
        public static float ChordLength(Collider collider, Vector3 entryPoint, Vector3 direction)
        {
            if (collider == null || direction.sqrMagnitude < 1e-10f) return 0f;
            direction.Normalize();
            float reach = collider.bounds.size.magnitude + 1f;
            var back = new Ray(entryPoint + direction * reach, -direction);
            return collider.Raycast(back, out RaycastHit exit, reach) ? Mathf.Max(0f, reach - exit.distance) : 0f;
        }

        /// <summary>Точка входа для попадания: у начальных перекрытий SphereCast возвращает point = 0.</summary>
        public static Vector3 EntryPoint(RadiationParticle particle, RaycastHit hit) =>
            hit.distance <= 0f && hit.point == Vector3.zero && particle != null ? particle.Position : hit.point;
    }
}
