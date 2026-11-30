using System.Runtime.CompilerServices;
using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>
    /// Чистое математическое ядро симуляции: только формулы, без сцены, рендера,
    /// физических запросов и колбэков кадра. Всё, что здесь есть, можно
    /// протестировать без Unity-сцены.
    /// </summary>
    public static class RadiationMath
    {
        /// <summary>I(d) = I0 · (r0 / max(r0, d))² — закон обратных квадратов с опорной дистанцией r0.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InverseSquare(float intensity, float distance, float referenceDistance)
        {
            float reference = referenceDistance > 0.0001f ? referenceDistance : 0.0001f;
            float d = distance > reference ? distance : reference;
            float value = intensity * reference * reference / (d * d);
            return value > 0f ? value : 0f;
        }

        /// <summary>T = exp(−μ·ρ·L) — экспоненциальное ослабление в слое толщиной L.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Transmission(float coefficient, float density, float length) =>
            Mathf.Exp(-Mathf.Max(0f, coefficient) * Mathf.Max(0f, density) * Mathf.Max(0f, length));

        /// <summary>Приращение дозы ∫I dt на отрезке пути L при скорости v: ΔD = I · L / v.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float DoseIncrement(float intensity, float pathLength, float speed) =>
            Mathf.Max(0f, intensity) * Mathf.Max(0f, pathLength) / Mathf.Max(0.001f, speed);

        /// <summary>Зеркальное отражение вектора скорости относительно нормали.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 Reflect(Vector3 velocity, Vector3 normal) =>
            velocity - 2f * Vector3.Dot(velocity, normal) * normal;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 Advance(Vector3 position, Vector3 velocity, float deltaTime) => position + velocity * deltaTime;

        /// <summary>Поворот скорости магнитным полем: |v| сохраняется, меняется только направление (сила Лоренца).</summary>
        public static Vector3 RotateByAngularVelocity(Vector3 velocity, Vector3 omega, float deltaTime)
        {
            float magnitude = omega.magnitude;
            if (magnitude <= 1e-6f) return velocity;
            return Quaternion.AngleAxis(-magnitude * deltaTime * Mathf.Rad2Deg, omega / magnitude) * velocity;
        }

        /// <summary>Равномерная выборка направления внутри сферического сегмента (конус с половинным углом angleDegrees).</summary>
        public static Vector3 ConeDirection(float angleDegrees, float azimuth01, float elevation01)
        {
            float z = Mathf.Lerp(Mathf.Cos(angleDegrees * Mathf.Deg2Rad), 1f, elevation01);
            float radial = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
            float phi = azimuth01 * Mathf.PI * 2f;
            return new Vector3(radial * Mathf.Cos(phi), radial * Mathf.Sin(phi), z);
        }
    }
}
