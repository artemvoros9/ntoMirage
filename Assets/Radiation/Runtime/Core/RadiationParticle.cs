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
        private static readonly Collider[] OverlapBuffer = new Collider[32];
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
        private bool hasSimulatedStep;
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
            hasSimulatedStep = false;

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

        /// <summary>
        /// Проверяет преграды, которые сдвинулись/повернулись между шагами физики
        /// или в Update. Без этой проверки быстро движущаяся навстречу стена
        /// «перепрыгивает» через частицу, и та оказывается за ней.
        /// </summary>
        internal void HandleMovedBarriers(System.Collections.Generic.List<RadiationParticleSimulation.MovedBarrier> movedBarriers)
        {
            if (!initialized || source == null || movedBarriers == null || movedBarriers.Count == 0) return;

            float radius = source.ParticleRadius;
            float skin = source.CollisionSkin;
            float padRadius = radius + skin;
            int mask = source.CollisionMask;
            Vector3 dir = velocity.sqrMagnitude > 1e-8f ? velocity.normalized : Vector3.forward;

            int bestIndex = -1;
            float bestTime = float.MaxValue;
            bool bestHasRayHit = false;
            RaycastHit bestRayHit = default;

            for (int i = 0; i < movedBarriers.Count; i++)
            {
                RadiationParticleSimulation.MovedBarrier moved = movedBarriers[i];
                if ((mask & moved.LayerBit) == 0) continue;
                Collider collider = moved.Collider;
                if (collider == null || !collider.enabled || collider == medium) continue;
                if (sourceTransform != null && collider.transform.IsChildOf(sourceTransform)) continue;

                RadiationColliderCache.Entry entry = RadiationColliderCache.Get(collider);
                if (entry.Ignored || entry.Volume != null) continue;

                if (!BoundsContainsExpanded(moved.SweptBounds, position, padRadius)) continue;

                bool hitFound = false;
                float hitTime = 1f;
                bool hasRayHit = false;
                RaycastHit rayHit = default;

                if (moved.BoxCollider != null)
                {
                    Vector3 boxCenter = moved.BoxCollider.center;
                    Vector3 halfExtents = moved.BoxCollider.size * 0.5f;
                    halfExtents.x = Mathf.Abs(halfExtents.x);
                    halfExtents.y = Mathf.Abs(halfExtents.y);
                    halfExtents.z = Mathf.Abs(halfExtents.z);
                    Vector3 lossy = moved.Transform.lossyScale;
                    Vector3 localPad = new Vector3(
                        padRadius / Mathf.Max(1e-5f, Mathf.Abs(lossy.x)),
                        padRadius / Mathf.Max(1e-5f, Mathf.Abs(lossy.y)),
                        padRadius / Mathf.Max(1e-5f, Mathf.Abs(lossy.z)));
                    Vector3 bMin = boxCenter - halfExtents - localPad;
                    Vector3 bMax = boxCenter + halfExtents + localPad;

                    Vector3 q1 = moved.CurrentWorldToLocal.MultiplyPoint3x4(position);
                    if (hasSimulatedStep)
                    {
                        Vector3 q0 = moved.PreviousWorldToLocal.MultiplyPoint3x4(position);
                        if (SegmentIntersectsAabb(q0, q1, bMin, bMax, out float tEnter))
                        {
                            hitFound = true;
                            hitTime = tEnter;
                        }
                    }
                    else if (PointInAabb(q1, bMin, bMax))
                    {
                        hitFound = true;
                        hitTime = 1f;
                    }
                }
                else
                {
                    if (hasSimulatedStep)
                    {
                        Vector3 pRel0 = moved.PreviousToCurrent.MultiplyPoint3x4(position);
                        Vector3 relDelta = position - pRel0;
                        float relDist = relDelta.magnitude;
                        if (relDist > 1e-6f && collider.Raycast(new Ray(pRel0, relDelta / relDist), out rayHit, relDist + padRadius))
                        {
                            hitFound = true;
                            hasRayHit = true;
                            hitTime = Mathf.Clamp01(rayHit.distance / relDist);
                        }
                    }
                    if (!hitFound && moved.SupportsClosestPoint)
                    {
                        Vector3 closest = collider.ClosestPoint(position);
                        if ((closest - position).sqrMagnitude <= padRadius * padRadius)
                        {
                            hitFound = true;
                            hitTime = 1f;
                        }
                    }
                }

                if (hitFound && hitTime < bestTime)
                {
                    bestTime = hitTime;
                    bestIndex = i;
                    bestHasRayHit = hasRayHit;
                    bestRayHit = rayHit;
                }
            }

            if (bestIndex < 0) return;

            RadiationParticleSimulation.MovedBarrier chosen = movedBarriers[bestIndex];
            if (chosen.Barrier == null || chosen.Barrier.opaque)
            {
                Despawn();
                return;
            }

            if (!bestHasRayHit)
            {
                Vector3 pRel0 = chosen.PreviousToCurrent.MultiplyPoint3x4(position);
                Vector3 relDelta = position - pRel0;
                float relDist = relDelta.magnitude;
                if (hasSimulatedStep && relDist > 1e-6f &&
                    chosen.Collider.Raycast(new Ray(pRel0, relDelta / relDist), out bestRayHit, relDist + padRadius))
                {
                    bestHasRayHit = true;
                }
                else
                {
                    bestHasRayHit = TryRaycastIntoCollider(chosen.Collider, position, dir, radius, out bestRayHit);
                }
            }

            if (!bestHasRayHit) return;

            RadiationInteractionResult result = chosen.Barrier.ProcessRadiation(this, bestRayHit);
            float intensityMultiplier = result.IntensityMultiplier;
            if (float.IsNaN(intensityMultiplier) || float.IsInfinity(intensityMultiplier))
                intensityMultiplier = 0f;
            transmission *= Mathf.Clamp01(intensityMultiplier);
            if (result.DestroyParticle)
            {
                Despawn();
                return;
            }

            if (result.Reflected)
            {
                velocity = RadiationMath.Reflect(velocity, bestRayHit.normal);
                if (Vector3.Dot(velocity, bestRayHit.normal) > 0f)
                    position = bestRayHit.point + bestRayHit.normal * (radius + skin);
            }
            else
            {
                velocity *= Mathf.Max(0f, result.SpeedMultiplier);
                medium = chosen.Collider;
                mediumRemaining = RadiationGeometry.ChordLength(medium, position, dir) + radius + skin;
            }
        }

        private static bool BoundsContainsExpanded(in Bounds bounds, Vector3 point, float margin)
        {
            Vector3 min = bounds.min;
            Vector3 max = bounds.max;
            return point.x >= min.x - margin && point.x <= max.x + margin &&
                   point.y >= min.y - margin && point.y <= max.y + margin &&
                   point.z >= min.z - margin && point.z <= max.z + margin;
        }

        private static bool PointInAabb(Vector3 p, Vector3 min, Vector3 max) =>
            p.x >= min.x && p.x <= max.x &&
            p.y >= min.y && p.y <= max.y &&
            p.z >= min.z && p.z <= max.z;

        private static bool SegmentIntersectsAabb(Vector3 q0, Vector3 q1, Vector3 min, Vector3 max, out float tEnter)
        {
            tEnter = 0f;
            float tExit = 1f;
            Vector3 d = q1 - q0;
            for (int axis = 0; axis < 3; axis++)
            {
                float origin = q0[axis];
                float dir = d[axis];
                float minV = min[axis];
                float maxV = max[axis];
                if (Mathf.Abs(dir) < 1e-8f)
                {
                    if (origin < minV || origin > maxV) return false;
                }
                else
                {
                    float inv = 1f / dir;
                    float t1 = (minV - origin) * inv;
                    float t2 = (maxV - origin) * inv;
                    if (t1 > t2) (t1, t2) = (t2, t1);
                    if (t1 > tEnter) tEnter = t1;
                    if (t2 < tExit) tExit = t2;
                    if (tEnter > tExit) return false;
                }
            }
            return true;
        }

        private static bool TryRaycastIntoCollider(Collider collider, Vector3 point, Vector3 dir, float radius, out RaycastHit hit)
        {
            hit = default;
            if (collider == null) return false;
            float reach = collider.bounds.size.magnitude + radius + 1f;
            if (dir.sqrMagnitude > 1e-8f)
            {
                Vector3 unitDir = dir.normalized;
                if (collider.Raycast(new Ray(point - unitDir * reach, unitDir), out hit, reach * 2f))
                    return true;
            }
            Vector3 toCenter = collider.bounds.center - point;
            if (toCenter.sqrMagnitude > 1e-10f)
            {
                Vector3 centerDir = toCenter.normalized;
                if (collider.Raycast(new Ray(point - centerDir * reach, centerDir), out hit, reach * 2f))
                    return true;
            }
            return false;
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
                bool fromOverlap = false;
                float near = float.MaxValue;
                RadiationColliderCache.Entry hitEntry = default;

                // Physics.SphereCastNonAlloc не гарантирует обнаружение коллайдеров,
                // внутри которых сфера уже находится в начале шага (например, когда
                // стена наехала на частицу). Проверяем перекрытие явно до каста.
                float overlapRadius = Mathf.Max(0.0001f, radius * 0.95f);
                int overlapCount = Physics.OverlapSphereNonAlloc(position, overlapRadius, OverlapBuffer,
                    mask, QueryTriggerInteraction.Collide);
                for (int overlapIndex = 0; overlapIndex < overlapCount; overlapIndex++)
                {
                    Collider collider = OverlapBuffer[overlapIndex];
                    if (collider == null || collider == ignored || collider == medium) continue;
                    RadiationColliderCache.Entry entry = RadiationColliderCache.Get(collider);
                    if (entry.Ignored || entry.Volume != null) continue;
                    if (sourceTransform != null && collider.transform.IsChildOf(sourceTransform)) continue;

                    if (entry.Interaction == null || (entry.Interaction is AttenuatingRadiationBarrier opaqueBarrier && opaqueBarrier.opaque))
                    {
                        Despawn();
                        break;
                    }

                    if (TryRaycastIntoCollider(collider, position, dir, radius, out hit))
                    {
                        near = 0f;
                        hitEntry = entry;
                        found = true;
                        fromOverlap = true;
                        break;
                    }
                }
                if (!initialized) break;

                if (!found)
                {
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
                }

                if (!found)
                {
                    MovePath(distance, dt);
                    remain -= dt;
                    continue;
                }

                float move = fromOverlap ? 0f : Mathf.Clamp(near - skin, 0f, distance);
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
                    if (fromOverlap && Vector3.Dot(velocity, hit.normal) > 0f)
                        position = hit.point + hit.normal * (radius + skin);
                }
                else
                {
                    velocity *= Mathf.Max(0f, result.SpeedMultiplier);
                    // Ослабление уже посчитано для всей хорды: проводим частицу
                    // сквозь тело без повторных срабатываний на каждом шаге.
                    Vector3 entryPoint = fromOverlap ? position : RadiationGeometry.EntryPoint(this, hit);
                    medium = hit.collider;
                    mediumRemaining = RadiationGeometry.ChordLength(medium, entryPoint, dir) + radius + skin;
                }

                position += (velocity.sqrMagnitude > 1e-8f ? velocity.normalized : dir) * skin;
                ignored = hit.collider;
                remain -= Mathf.Max(used, 1e-5f);
            }

            if (initialized)
            {
                hasSimulatedStep = true;
                transform.position = position;
            }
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
