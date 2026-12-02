using System.Runtime.CompilerServices;
using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>
    /// Частица излучения — отдельный физический объект (kinematic Rigidbody +
    /// SphereCollider), для которого ядро индивидуально считает движение и
    /// столкновения. Класс не содержит визуальной логики: прозрачность и размер
    /// рисует <c>RadiationParticleView</c> по <see cref="IntensityRatio"/>.
    ///
    /// Модель интенсивности: I = I0 · transmission · InverseSquare(путь).
    /// transmission стартует с 1 и только умножается на ослабления преград.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(SphereCollider))]
    public sealed class RadiationParticle : MonoBehaviour
    {
        private const int MaxSubsteps = 256;
        // Буферы запросов общие: симуляция однопоточная, а у 5000 частиц
        // собственные массивы по 16 элементов — лишние ~2 МБ.
        private static readonly RaycastHit[] CastBuffer = new RaycastHit[32];
        private static readonly Collider[] VolumeBuffer = new Collider[32];

        private Rigidbody body;
        private SphereCollider particleCollider;
        private RadiationSource source;
        private Transform sourceTransform;
        private Vector3 position;
        private Vector3 velocity;
        private float remainingLifetime;
        private float initialIntensity;
        private float transmission;
        private float traveledDistance;
        // Временная точка, в которой объём запрашивает интенсивность (середина
        // пересечённого сегмента). -1 означает текущую позицию частицы.
        private float intensityProbeDistance = -1f;
        private float volumeSpeedMultiplier = 1f;
        private bool initialized;
        // Тело, сквозь которое частица сейчас проходит по хорде (после
        // неотражающего взаимодействия). Пока остаток хорды > 0, повторные
        // попадания в это тело не обрабатываются.
        private Collider medium;
        private float mediumRemaining;

        internal int SimulationIndex = -1;

        public float Intensity
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => source == null ? 0f : source.ComputeIntensityAtDistance(
                intensityProbeDistance >= 0f ? intensityProbeDistance : traveledDistance,
                initialIntensity * transmission);
        }

        /// <summary>I / I0 в диапазоне 0…1 — основа визуализации.</summary>
        public float IntensityRatio => initialIntensity > 0.0001f ? Mathf.Clamp01(Intensity / initialIntensity) : 0f;
        public float RemainingLifetime => remainingLifetime;
        public Vector3 Velocity => velocity;
        public Vector3 Position => position;
        public RadiationSource Source => source;
        public RadiationParticleType ParticleType { get; private set; }
        public float ChargeToMass => RadiationParticleProperties.ChargeToMass(ParticleType);
        public float InitialIntensityValue => initialIntensity;
        public float TraveledDistance => traveledDistance;
        public float Transmission => transmission;
        public bool IsAlive => initialized;

        /// <summary>Немедленно убрать частицу из симуляции (меню частиц, очистка).</summary>
        public void Retire() => Despawn();

        /// <summary>Домножить пропускание (для объёмов вроде газового замедлителя).</summary>
        public void Attenuate(float multiplier) => transmission *= Mathf.Clamp01(multiplier);

        public void Initialize(RadiationSource owner, Vector3 direction, float speed, float lifetime, float initialValue)
        {
            source = owner;
            sourceTransform = owner != null ? owner.transform : null;
            ParticleType = owner != null ? owner.ParticleType : RadiationParticleType.Alpha;
            velocity = (direction.sqrMagnitude > .000001f ? direction.normalized : Vector3.forward) * Mathf.Max(0, speed);
            remainingLifetime = Mathf.Max(0, lifetime);
            initialIntensity = Mathf.Max(0, initialValue);
            transmission = 1f;
            traveledDistance = 0f;
            intensityProbeDistance = -1f;
            volumeSpeedMultiplier = 1f;
            medium = null;
            mediumRemaining = 0f;
            position = transform.position;
            initialized = true;

            if (body == null) body = GetComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            if (particleCollider == null) particleCollider = GetComponent<SphereCollider>();
            if (particleCollider != null)
            {
                // Коллайдер частицы описывает её физический радиус; запросы
                // идут через SphereCast, поэтому сам коллайдер выключен.
                particleCollider.enabled = false;
                particleCollider.radius = 0.5f;
            }
            // Визуальный размер задаётся RadiationParticleView; физика использует
            // ParticleRadius в SphereCast и не меняет Transform.localScale.
            gameObject.SetActive(true);
            RadiationParticleSimulation.Register(this);
            RadiationSimulationEvents.RaiseParticleSpawned(this);
        }

        private void Awake()
        {
            body = GetComponent<Rigidbody>();
            particleCollider = GetComponent<SphereCollider>();
            body.isKinematic = true;
            body.useGravity = false;
        }

        private void OnDisable()
        {
            // Источник может выключить частицы пачкой (OnDisable источника).
            if (SimulationIndex >= 0) RadiationParticleSimulation.Unregister(this);
            initialized = false;
        }

        private void OnDestroy()
        {
            if (SimulationIndex >= 0) RadiationParticleSimulation.Unregister(this);
        }

        /// <summary>Шаг физики частицы. Возвращает число выполненных подшагов.</summary>
        internal int Simulate(float deltaTime)
        {
            if (!initialized) return 0;
            if (source == null)
            {
                Despawn();
                return 0;
            }

            float radius = source.ParticleRadius;
            float skin = source.CollisionSkin;
            int mask = source.CollisionMask;
            float remain = deltaTime;
            Collider ignored = null;
            int guard = 0;
            while (remain > 1e-6f && initialized && guard < MaxSubsteps)
            {
                guard++;
                if (remainingLifetime <= 0f)
                {
                    Despawn();
                    break;
                }

                float dt = Mathf.Min(remain, remainingLifetime);
                Vector3 omega = RadiationMagnet.EvaluateAngularVelocity(position, velocity, this);
                // Гамма-кванты нейтральны: магнитное поле не меняет их траекторию.
                float omegaMagnitude = ParticleType == RadiationParticleType.Gamma ? 0f : omega.magnitude;
                // Магнитное поле поворачивает скорость, не меняя модуль. Подшаги
                // держат касты близко к искривлённой траектории.
                if (omegaMagnitude > 1e-6f)
                {
                    dt = Mathf.Min(dt, 0.1f / omegaMagnitude);
                    velocity = RadiationMath.RotateByAngularVelocity(velocity, omega, dt);
                }

                float speedNow = velocity.magnitude;
                if (speedNow <= 1e-6f)
                {
                    Despawn();
                    break;
                }

                float distance = speedNow * dt;
                Vector3 dir = velocity / speedNow;
                RaycastHit hit = default;
                bool found = false;
                float near = float.MaxValue;
                RadiationColliderCache.Entry hitEntry = default;

                int hitCount = Physics.SphereCastNonAlloc(position, radius, dir, CastBuffer,
                    distance + skin, mask, QueryTriggerInteraction.Collide);
                for (int hitIndex = 0; hitIndex < hitCount; hitIndex++)
                {
                    RaycastHit currentHit = CastBuffer[hitIndex];
                    Collider collider = currentHit.collider;
                    if (collider == null || collider == ignored || collider == medium) continue;
                    if (currentHit.distance >= near) continue;
                    RadiationColliderCache.Entry entry = RadiationColliderCache.Get(collider);
                    // Объёмы обрабатываются по пути (ApplyVolumesAlongSegment), а
                    // корпус своего излучателя частица не задевает.
                    if (entry.Ignored || entry.Volume != null) continue;
                    if (sourceTransform != null && collider.transform.IsChildOf(sourceTransform)) continue;
                    near = currentHit.distance;
                    hit = currentHit;
                    hitEntry = entry;
                    found = true;
                }

                if (!found)
                {
                    MovePath(distance, dt);
                    remain -= dt;
                    continue;
                }

                float move = Mathf.Clamp(near - skin, 0f, distance);
                float used = move / speedNow;
                MovePath(move, used);
                if (!initialized) break;

                IRadiationInteraction interaction = hitEntry.Interaction;
                if (interaction == null)
                {
                    // Тело без интерфейса взаимодействия (пол, корпус магнита) поглощает частицу.
                    Despawn();
                    break;
                }

                RadiationInteractionResult result = interaction.ProcessRadiation(this, hit);
                // Внешние взаимодействия могут быть пользовательскими компонентами:
                // не допускаем NaN/Infinity в состояние частицы.
                float intensityMultiplier = result.IntensityMultiplier;
                if (float.IsNaN(intensityMultiplier) || float.IsInfinity(intensityMultiplier))
                    intensityMultiplier = 0f;
                transmission *= Mathf.Clamp01(intensityMultiplier);
                if (result.DestroyParticle)
                {
                    Despawn();
                    break;
                }

                if (result.Reflected)
                {
                    velocity = RadiationMath.Reflect(velocity, hit.normal);
                }
                else
                {
                    velocity *= Mathf.Max(0f, result.SpeedMultiplier);
                    // Ослабление уже посчитано для всей хорды: проводим частицу
                    // сквозь тело без повторных срабатываний на каждом шаге.
                    Vector3 entryPoint = RadiationGeometry.EntryPoint(this, hit);
                    medium = hit.collider;
                    mediumRemaining = RadiationGeometry.ChordLength(medium, entryPoint, dir) + radius + skin;
                }

                position += (velocity.sqrMagnitude > 1e-8f ? velocity.normalized : dir) * skin;
                ignored = hit.collider;
                remain -= Mathf.Max(used, 1e-5f);
            }

            if (initialized) transform.position = position;
            return guard;
        }

        private void MovePath(float distance, float time)
        {
            Vector3 start = position;
            float startDistance = traveledDistance;
            Vector3 direction = velocity.sqrMagnitude > 1e-8f ? velocity.normalized : Vector3.zero;

            position += direction * distance;
            traveledDistance += distance;
            remainingLifetime -= time;
            if (medium != null)
            {
                mediumRemaining -= distance;
                if (mediumRemaining <= 0f) medium = null;
            }
            ApplyVolumesAlongSegment(start, position, distance, startDistance);
        }

        private void ApplyVolumesAlongSegment(Vector3 start, Vector3 end, float distance, float startDistance)
        {
            if (distance <= 1e-6f) return;
            // Без единого объёма в сцене запрос гарантированно пуст: пропускаем
            // дорогой OverlapCapsule на каждом подшаге, сохраняя поведение.
            if (!RadiationVolumeRegistry.HasVolumes) return;
            int colliderCount = Physics.OverlapCapsuleNonAlloc(start, end, source.ParticleRadius,
                VolumeBuffer, source.CollisionMask, QueryTriggerInteraction.Collide);
            Vector3 direction = (end - start) / distance;
            float nextSpeedMultiplier = 1f;
            for (int colliderIndex = 0; colliderIndex < colliderCount; colliderIndex++)
            {
                Collider collider = VolumeBuffer[colliderIndex];
                if (collider == null) continue;
                IRadiationVolume volume = RadiationColliderCache.Get(collider).Volume;
                if (volume == null || (volume is Behaviour behaviour && !behaviour.isActiveAndEnabled)) continue;

                // Сферы (дозиметры поля) — самый массовый случай: хорда считается
                // аналитически, без двух физических рейкастов на каждую частицу
                // на каждом подшаге. Это снимает основную нагрузку, когда тысячи
                // частиц пролетают сквозь поле дозиметров.
                float entry, exit;
                Bounds volumeBounds = collider.bounds;
                bool isUniformSphere = false;
                if (collider is SphereCollider)
                {
                    // Формула ниже точна только для сферы с равномерным масштабом.
                    // Неравномерно сжатая сфера — эллипсоид, для неё остаётся рейкаст.
                    Vector3 extents = volumeBounds.extents;
                    isUniformSphere = Mathf.Approximately(extents.x, extents.y) && Mathf.Approximately(extents.y, extents.z);
                }
                if (isUniformSphere)
                {
                    Vector3 center = volumeBounds.center;
                    float radius = volumeBounds.extents.x;
                    Vector3 toCenter = start - center;
                    float b = Vector3.Dot(toCenter, direction);
                    float c = Vector3.Dot(toCenter, toCenter) - radius * radius;
                    float discriminant = b * b - c;
                    if (discriminant < 0f) continue;
                    float root = Mathf.Sqrt(discriminant);
                    entry = Mathf.Clamp(-b - root, 0f, distance);
                    exit = Mathf.Clamp(-b + root, 0f, distance);
                }
                else
                {
                    // Лучи изнутри коллайдера не видят выходную грань, поэтому
                    // пускаем их снаружи с обоих концов и обрезаем по отрезку шага.
                    float padding = volumeBounds.size.magnitude + distance + 1f;
                    float castLength = 2f * padding + distance;
                    if (!collider.Raycast(new Ray(start - direction * padding, direction), out RaycastHit entryHit, castLength)
                        || !collider.Raycast(new Ray(end + direction * padding, -direction), out RaycastHit exitHit, castLength))
                    {
                        continue;
                    }
                    entry = Mathf.Clamp(entryHit.distance - padding, 0f, distance);
                    float unclippedExit = distance + padding - exitHit.distance;
                    exit = Mathf.Clamp(unclippedExit, 0f, distance);
                }
                float path = exit - entry;
                if (path <= 1e-6f) continue;

                // Интенсивность для объёма берётся в середине пройденного внутри
                // него отрезка, а не в конце шага.
                intensityProbeDistance = startDistance + (entry + exit) * 0.5f;
                volume.ProcessVolume(this, path);
                intensityProbeDistance = -1f;
                if (!initialized) return;

                // Множитель задаётся относительно скорости источника: повторное
                // умножение текущей скорости на каждом шаге асимптотически
                // остановило бы частицу у границы объёма.
                // Состояние замедлителя определяется положением конца сегмента:
                // после выхода скорость возвращается к скорости источника.
                if (exit >= distance - 1e-5f)
                    nextSpeedMultiplier = Mathf.Min(nextSpeedMultiplier, Mathf.Clamp(volume.GetSpeedMultiplier(this), .01f, 1f));
            }
            if (!Mathf.Approximately(nextSpeedMultiplier, volumeSpeedMultiplier))
            {
                velocity *= nextSpeedMultiplier / volumeSpeedMultiplier;
                volumeSpeedMultiplier = nextSpeedMultiplier;
            }
        }

        private void Despawn()
        {
            if (!initialized && SimulationIndex < 0 && !gameObject.activeSelf) return;
            initialized = false;
            medium = null;
            RadiationParticleSimulation.Unregister(this);
            RadiationSimulationEvents.RaiseParticleDespawned(this);
            if (particleCollider != null) particleCollider.enabled = false;
            if (source != null) source.Release(this);
            gameObject.SetActive(false);
        }
    }
}
