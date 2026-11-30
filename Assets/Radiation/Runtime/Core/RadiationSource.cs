using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace RadiationSimulation
{
    public enum RadiationFlowShape { Omnidirectional, Cone, Ray }
    public enum RadiationParticleType { Alpha, Beta, Gamma }

    public static class RadiationParticleProperties
    {
        // Scaled simulation units: alpha nuclei are positive and heavy, beta
        // electrons are negative and light. Their opposite q/m signs make them
        // turn in opposite directions in the same magnetic field.
        public static float ChargeToMass(RadiationParticleType type) =>
            type == RadiationParticleType.Beta ? -2.5f : type == RadiationParticleType.Gamma ? 0f : 0.5f;
    }

    /// <summary>
    /// Настраиваемый излучатель. Частицы берутся из пула (без Instantiate/Destroy
    /// во время работы), пул заранее прогревается.
    /// </summary>
    public sealed class RadiationSource : MonoBehaviour, IInspectable, IRadiationEmitterControl
    {
        [Header("Emission")]
        [SerializeField] private RadiationParticle particlePrefab;
        [SerializeField] private RadiationParticleType particleType = RadiationParticleType.Alpha;
        [SerializeField, Min(0f)] private float emissionRate = 40f;
        [SerializeField, Min(1)] private int maxParticles = 500;
        [SerializeField, Min(0.01f)] private float particleSpeed = 8f;
        [SerializeField, Min(0.01f)] private float lifetime = 6f;
        [SerializeField, Range(0f, 1f)] private float lifetimeVariation = 0.25f;
        [SerializeField, Min(0f)] private float initialIntensity = 1f;
        [SerializeField, Min(0.0001f)] private float referenceDistance = 1f;
        [SerializeField] private RadiationFlowShape flowShape = RadiationFlowShape.Omnidirectional;
        [SerializeField, Range(0f, 180f)] private float coneAngle = 30f;
        [SerializeField] private LayerMask collisionMask = ~0;
        [SerializeField, Min(0.0001f)] private float minimumIntensity = 0.001f;
        [SerializeField, Min(0.0001f)] private float collisionSkin = 0.002f;
        [SerializeField, Min(0.001f)] private float minParticleSize = 0.015f;
        [SerializeField, Min(0.001f)] private float maxParticleSize = 0.06f;
        [SerializeField, Min(0.0001f)] private float particleRadius = 0.01f;

        private readonly Stack<RadiationParticle> pool = new();
        private readonly HashSet<RadiationParticle> activeParticles = new();
        private readonly List<RadiationParticle> scratch = new();
        private float emissionAccumulator;
        private bool warnedMissingPrefab;
        private bool registered;

        public RadiationParticleType ParticleType => particleType;
        public void SetParticleType(RadiationParticleType type) => particleType = type;
        public RadiationParticle ParticlePrefab => particlePrefab;
        public float InitialIntensity => initialIntensity;
        public float ReferenceDistance => referenceDistance;
        public float MinimumIntensity => minimumIntensity;
        public float CollisionSkin => collisionSkin;
        public float MinParticleSize => minParticleSize;
        public float MaxParticleSize => maxParticleSize;
        public LayerMask CollisionMask => collisionMask;
        public float EmissionRate => emissionRate;
        public int MaxParticles => maxParticles;
        public float ParticleSpeed => particleSpeed;
        public float Lifetime => lifetime;
        public float LifetimeVariation => lifetimeVariation;
        public float ConeAngle => coneAngle;
        public RadiationFlowShape FlowShape => flowShape;
        public int ActiveParticleCount => activeParticles.Count;
        public float ParticleRadius => particleRadius;
        public int PooledParticleCount => pool.Count;

        public float SampleLifetime()
        {
            return lifetime * Mathf.Lerp(1f - lifetimeVariation, 1f + lifetimeVariation, Random.value);
        }

        public void ConfigureRuntime(float rate, float speed, float life, float variation, float intensity, float cone, RadiationFlowShape shape)
        {
            emissionRate = Mathf.Max(0f, rate);
            particleSpeed = Mathf.Max(0.01f, speed);
            lifetime = Mathf.Max(0.01f, life);
            lifetimeVariation = Mathf.Clamp01(variation);
            initialIntensity = Mathf.Max(0f, intensity);
            coneAngle = Mathf.Clamp(cone, 0f, 180f);
            flowShape = shape;
        }

        public void CopyConfigurationFrom(RadiationSource other)
        {
            if (other == null) return;
            particlePrefab = other.particlePrefab;
            particleType = other.particleType;
            emissionRate = other.emissionRate;
            maxParticles = other.maxParticles;
            particleSpeed = other.particleSpeed;
            lifetime = other.lifetime;
            lifetimeVariation = other.lifetimeVariation;
            initialIntensity = other.initialIntensity;
            referenceDistance = other.referenceDistance;
            flowShape = other.flowShape;
            coneAngle = other.coneAngle;
            collisionMask = other.collisionMask;
            minimumIntensity = other.minimumIntensity;
            collisionSkin = other.collisionSkin;
            minParticleSize = other.minParticleSize;
            maxParticleSize = other.maxParticleSize;
            particleRadius = other.particleRadius;
        }

        public void SetEmission(float rate, float intensity, RadiationFlowShape shape)
        {
            emissionRate = Mathf.Max(0f, rate);
            initialIntensity = Mathf.Max(0f, intensity);
            flowShape = shape;
        }

        public void ConfigureEmissionProperties(float rate, float speed, float life, float variation, float intensity)
        {
            emissionRate = Mathf.Max(0f, rate);
            particleSpeed = Mathf.Max(.01f, speed);
            lifetime = Mathf.Max(.01f, life);
            lifetimeVariation = Mathf.Clamp01(variation);
            initialIntensity = Mathf.Max(0f, intensity);
        }

        public void ConfigureAdvanced(float newMaxParticles, float newVariation, float newIntensity, float newReferenceDistance,
            float newConeAngle, float newMinParticleSize, float newMaxParticleSize, float newParticleRadius)
        {
            maxParticles = Mathf.Max(1, Mathf.RoundToInt(newMaxParticles));
            lifetimeVariation = Mathf.Clamp01(newVariation);
            initialIntensity = Mathf.Max(0f, newIntensity);
            referenceDistance = Mathf.Max(.0001f, newReferenceDistance);
            coneAngle = Mathf.Clamp(newConeAngle, 0f, 180f);
            minParticleSize = Mathf.Max(.001f, newMinParticleSize);
            maxParticleSize = Mathf.Max(minParticleSize, newMaxParticleSize);
            particleRadius = Mathf.Max(.0001f, newParticleRadius);
        }

        public void SetMaxParticles(int value) => maxParticles = Mathf.Max(1, value);

        private void OnEnable()
        {
            if (!registered)
            {
                RadiationParticleSimulation.RegisterEmitter();
                registered = true;
            }
        }

        private void Start()
        {
            // Прогреваем весь допустимый пул заранее: Emit не должен создавать
            // GameObject во время работы симуляции.
            Prewarm(maxParticles);
        }

        /// <summary>Создать частицы в пуле заранее, чтобы выстрел не вызывал Instantiate.</summary>
        public void Prewarm(int count)
        {
            if (particlePrefab == null) return;
            int capacity = Mathf.Clamp(count, 0, maxParticles);
            activeParticles.EnsureCapacity(capacity);
            scratch.Capacity = Mathf.Max(scratch.Capacity, capacity);
            RadiationParticleSimulation.Reserve(capacity);
            int target = capacity - pool.Count - activeParticles.Count;
            for (int i = 0; i < target; i++)
            {
                RadiationParticle particle = Instantiate(particlePrefab);
                DisableLegacyRenderers(particle);
                particle.gameObject.SetActive(false);
                pool.Push(particle);
            }
        }

        private void Update()
        {
            if (emissionRate <= 0f) return;
            if (particlePrefab == null)
            {
                WarnMissingPrefab();
                return;
            }
            emissionAccumulator += emissionRate * Time.deltaTime;
            int available = Mathf.Max(0, maxParticles - activeParticles.Count);
            int count = Mathf.Min(Mathf.FloorToInt(emissionAccumulator), available);
            emissionAccumulator -= Mathf.Floor(emissionAccumulator);
            for (int i = 0; i < count; i++)
            {
                if (!Emit()) break;
            }
        }

        /// <summary>Разовый залп: не зависит от EmissionRate и не копит аккумулятор.</summary>
        public int EmitBurst(int count)
        {
            if (count <= 0 || !isActiveAndEnabled) return 0;
            int emitted = 0;
            int available = Mathf.Max(0, maxParticles - activeParticles.Count);
            int total = Mathf.Min(count, available);
            for (int i = 0; i < total; i++)
            {
                if (!Emit()) break;
                emitted++;
            }
            return emitted;
        }

        /// <summary>Мгновенно убирает все частицы источника, не трогая настройки эмиссии.</summary>
        public void ClearParticles()
        {
            if (activeParticles.Count == 0) return;
            // Retire() меняет activeParticles через Release(), поэтому работаем по копии.
            scratch.Clear();
            foreach (RadiationParticle particle in activeParticles) scratch.Add(particle);
            for (int i = 0; i < scratch.Count; i++)
            {
                if (scratch[i] != null) scratch[i].Retire();
            }
            scratch.Clear();
            activeParticles.Clear();
        }

        /// <summary>Копия активных частиц (набор меняется между проходами IMGUI).</summary>
        public void CopyActiveParticles(List<RadiationParticle> destination)
        {
            if (destination == null) return;
            destination.Clear();
            foreach (RadiationParticle particle in activeParticles)
            {
                if (particle != null) destination.Add(particle);
            }
        }

        private void WarnMissingPrefab()
        {
            if (warnedMissingPrefab) return;
            Debug.LogError($"{name}: назначьте 'Префаб частицы' с RadiationParticle, Rigidbody и Collider.", this);
            warnedMissingPrefab = true;
        }

        private bool Emit()
        {
            if (particlePrefab == null)
            {
                WarnMissingPrefab();
                return false;
            }
            RadiationParticle particle = null;
            while (pool.Count > 0 && particle == null) particle = pool.Pop();
            // Runtime Instantiate запрещён: если пул исчерпан, пропускаем эмиссию.
            if (particle == null) return false;
            Transform particleTransform = particle.transform;
            // Частица движется в мировом пространстве и не наследует движение
            // источника (важно для активированного критического объекта).
            if (particleTransform.parent != null) particleTransform.SetParent(null, true);
            particleTransform.SetPositionAndRotation(transform.position, transform.rotation);
            activeParticles.Add(particle);
            particle.Initialize(this, SampleDirection(), particleSpeed, SampleLifetime(), initialIntensity);
            return true;
        }

        private Vector3 SampleDirection()
        {
            if (flowShape == RadiationFlowShape.Ray) return transform.forward;
            if (flowShape == RadiationFlowShape.Cone)
            {
                Vector3 local = RadiationMath.ConeDirection(coneAngle, Random.value, Random.value);
                return transform.TransformDirection(local).normalized;
            }
            return Random.onUnitSphere;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ComputeIntensityAtDistance(float distance, float currentIntensity)
        {
            return RadiationMath.InverseSquare(currentIntensity, distance, referenceDistance);
        }

        public void Release(RadiationParticle particle)
        {
            if (particle == null) return;
            if (activeParticles.Remove(particle)) pool.Push(particle);
        }

        private static void DisableLegacyRenderers(RadiationParticle particle)
        {
            if (particle == null) return;
            foreach (Renderer renderer in particle.GetComponentsInChildren<Renderer>(true))
                renderer.enabled = false;
        }

        private void OnDisable()
        {
            if (registered)
            {
                RadiationParticleSimulation.UnregisterEmitter();
                registered = false;
            }
            scratch.Clear();
            foreach (RadiationParticle particle in activeParticles) scratch.Add(particle);
            for (int i = 0; i < scratch.Count; i++)
            {
                RadiationParticle particle = scratch[i];
                if (particle == null) continue;
                particle.Retire();
            }
            scratch.Clear();
            activeParticles.Clear();
        }

        private void OnDestroy()
        {
            // Пул живёт в корне сцены; при удалении источника освобождаем его.
            while (pool.Count > 0)
            {
                RadiationParticle particle = pool.Pop();
                if (particle != null) Destroy(particle.gameObject);
            }
        }

        private void OnValidate()
        {
            maxParticles = Mathf.Max(1, maxParticles);
            referenceDistance = Mathf.Max(0.0001f, referenceDistance);
            particleRadius = Mathf.Max(0.001f, particleRadius);
            if (flowShape == RadiationFlowShape.Ray) coneAngle = 0f;
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1f, 0.65f, 0.1f, 0.35f);
            Gizmos.DrawWireSphere(transform.position, 0.12f);
            if (flowShape != RadiationFlowShape.Omnidirectional)
                Gizmos.DrawRay(transform.position, transform.forward * 2f);
        }

        // ───────────── IRadiationEmitterControl ─────────────
        string IRadiationEmitterControl.EmitterName => gameObject.name;

        public bool EmissionEnabled
        {
            get => gameObject.activeSelf;
            set
            {
                if (gameObject.activeSelf == value) return;
                if (!value) ClearParticles();
                gameObject.SetActive(value);
            }
        }

        public void CopyParticleInfo(List<RadiationParticleInfo> destination, int maxCount)
        {
            if (destination == null) return;
            foreach (RadiationParticle particle in activeParticles)
            {
                if (destination.Count >= maxCount) break;
                if (particle == null) continue;
                destination.Add(new RadiationParticleInfo(particle.ParticleType, particle.Intensity,
                    particle.RemainingLifetime, particle.TraveledDistance, particle.Velocity.magnitude));
            }
        }

        // ───────────── IInspectable ─────────────
        private static readonly string[] TypeOptions = { "Альфа", "Бета", "Гамма" };
        private static readonly string[] ShapeOptions = { "Сфера", "Конус", "Луч" };
        private const int PRate = 1, PSpeed = 2, PLife = 3, PVariation = 4, PIntensity = 5, PCone = 6, PMax = 7,
            PReference = 8, PMinSize = 9, PMaxSize = 10, PRadius = 11, PType = 12, PShape = 13;

        public string InspectorTitle => "Излучатель";
        public string InspectorSummary =>
            $"{particleType switch { RadiationParticleType.Beta => "β", RadiationParticleType.Gamma => "γ", _ => "α" }} · эмиссия {emissionRate:0.#}/с · частиц {activeParticles.Count}/{maxParticles} · {ShapeOptions[(int)flowShape].ToLowerInvariant()}";
        public int InspectorOrder => 1;
        public InspectableRole SelectionRole => InspectableRole.Emitter;
        public bool CanBeSelected => true;

        public void DescribeProperties(List<InspectField> fields)
        {
            fields.Add(InspectField.Info($"Активно {activeParticles.Count} / {maxParticles} · в пуле {pool.Count}"));
            fields.Add(InspectField.Slider(PRate, "Частота эмиссии", emissionRate, 0f, 500f, "0.0 '/с'", "Сколько частиц выпускается в секунду; 0 останавливает эмиссию."));
            fields.Add(InspectField.Slider(PSpeed, "Скорость частиц", particleSpeed, .1f, 50f, "0.0", "Начальная скорость испускаемых частиц."));
            fields.Add(InspectField.Slider(PLife, "Время жизни", lifetime, .1f, 30f, "0.0 'с'", "Через сколько секунд частица исчезает."));
            fields.Add(InspectField.Choice(PType, "Тип частиц", (int)particleType, TypeOptions));
            fields.Add(InspectField.Choice(PShape, "Форма потока", (int)flowShape, ShapeOptions));
            fields.Add(InspectField.Slider(PVariation, "Разброс времени жизни", lifetimeVariation, 0f, 1f, "0.00", "Случайное отклонение срока жизни каждой частицы."));
            fields.Add(InspectField.Slider(PIntensity, "Начальная интенсивность", initialIntensity, 0f, 50f, "0.00", "Интенсивность частицы при рождении."));
            fields.Add(InspectField.Slider(PCone, "Угол конуса", coneAngle, 0f, 180f, "0'°'", "Половинный угол раствора в режиме «Конус»."));
            fields.Add(InspectField.IntSlider(PMax, "Максимум частиц", maxParticles, 1, 10000, "Предел одновременно активных частиц источника."));
            fields.Add(InspectField.Slider(PReference, "Опорная дистанция", referenceDistance, .01f, 20f, "0.00", "До этой дистанции спада нет, дальше — обратные квадраты."));
            fields.Add(InspectField.Slider(PMinSize, "Мин. размер частицы", minParticleSize, .001f, .5f, "0.000", "Нижняя граница визуального размера частицы."));
            fields.Add(InspectField.Slider(PMaxSize, "Макс. размер частицы", maxParticleSize, .001f, 1f, "0.000", "Верхняя граница визуального размера частицы."));
            fields.Add(InspectField.Slider(PRadius, "Радиус столкновения", particleRadius, .001f, .5f, "0.000", "Физический радиус частицы для столкновений."));
        }

        public void ApplyProperties(in InspectData data)
        {
            switch (data.PropertyId)
            {
                case PRate: emissionRate = Mathf.Max(0f, data.Value); break;
                case PSpeed: particleSpeed = Mathf.Max(.01f, data.Value); break;
                case PLife: lifetime = Mathf.Max(.01f, data.Value); break;
                case PVariation: lifetimeVariation = Mathf.Clamp01(data.Value); break;
                case PIntensity: initialIntensity = Mathf.Max(0f, data.Value); break;
                case PCone: coneAngle = Mathf.Clamp(data.Value, 0f, 180f); break;
                case PMax: maxParticles = Mathf.Max(1, data.AsInt); break;
                case PReference: referenceDistance = Mathf.Max(.0001f, data.Value); break;
                case PMinSize: minParticleSize = Mathf.Max(.001f, data.Value); maxParticleSize = Mathf.Max(minParticleSize, maxParticleSize); break;
                case PMaxSize: maxParticleSize = Mathf.Max(minParticleSize, data.Value); break;
                case PRadius: particleRadius = Mathf.Max(.0001f, data.Value); break;
                case PType: particleType = (RadiationParticleType)Mathf.Clamp(data.AsInt, 0, 2); break;
                case PShape: flowShape = (RadiationFlowShape)Mathf.Clamp(data.AsInt, 0, 2); break;
            }
        }
    }
}
