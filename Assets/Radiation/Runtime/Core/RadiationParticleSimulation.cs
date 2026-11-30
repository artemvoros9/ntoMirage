using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RadiationSimulation
{
    /// <summary>События ядра. Подписчики (визуализация, UI) необязательны: ядро работает без них.</summary>
    public static class RadiationSimulationEvents
    {
        public static event Action<RadiationParticle> ParticleSpawned;
        public static event Action<RadiationParticle> ParticleDespawned;
        public static event Action<CriticalRadiationObject> CriticalObjectActivated;

        internal static void RaiseParticleSpawned(RadiationParticle particle) => ParticleSpawned?.Invoke(particle);
        internal static void RaiseParticleDespawned(RadiationParticle particle) => ParticleDespawned?.Invoke(particle);
        internal static void RaiseCriticalObjectActivated(CriticalRadiationObject critical) => CriticalObjectActivated?.Invoke(critical);
    }

    /// <summary>
    /// Единый цикл физики частиц. Вместо тысяч отдельных FixedUpdate один
    /// менеджер раз за физический шаг синхронизирует трансформы и проходит по
    /// плотному списку активных частиц. Каждая частица по-прежнему отдельный
    /// объект со своим вектором скорости и столкновениями.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    [AddComponentMenu("")]
    public sealed class RadiationParticleSimulation : MonoBehaviour, IRadiationTelemetry
    {
        private static readonly List<RadiationParticle> Active = new(1024);
        private static RadiationParticleSimulation instance;
        private static readonly Stopwatch StepWatch = new();
        private static float lastStepMilliseconds;
        private static int lastStepSubsteps;
        private static int activeEmitters;
        private static readonly ProfilerMarker StepMarker = new("Radiation.FixedStep");
#if DEVELOPMENT_BUILD || UNITY_EDITOR
        internal static bool MeasureAllocations;
        internal static long StepAllocatedBytes { get; private set; }
#endif

        /// <summary>Телеметрия для UI через интерфейс.</summary>
        public static IRadiationTelemetry Telemetry => EnsureInstance();

        public static IReadOnlyList<RadiationParticle> ActiveParticles => Active;
        public static int Count => Active.Count;
        internal static void Reserve(int count) => Active.Capacity = Mathf.Max(Active.Capacity, Active.Count + count);

        int IRadiationTelemetry.ActiveParticleCount => Active.Count;
        int IRadiationTelemetry.ActiveEmitterCount => activeEmitters;
        float IRadiationTelemetry.LastStepMilliseconds => lastStepMilliseconds;
        int IRadiationTelemetry.LastStepSubsteps => lastStepSubsteps;

        internal static void RegisterEmitter() => activeEmitters++;
        internal static void UnregisterEmitter() => activeEmitters = Mathf.Max(0, activeEmitters - 1);

        internal static void Register(RadiationParticle particle)
        {
            if (particle.SimulationIndex >= 0) return;
            EnsureInstance();
            particle.SimulationIndex = Active.Count;
            Active.Add(particle);
        }

        internal static void Unregister(RadiationParticle particle)
        {
            int index = particle.SimulationIndex;
            if (index < 0) return;
            int last = Active.Count - 1;
            if (index <= last && ReferenceEquals(Active[index], particle))
            {
                RadiationParticle moved = Active[last];
                Active[index] = moved;
                moved.SimulationIndex = index;
                Active.RemoveAt(last);
            }
            particle.SimulationIndex = -1;
        }

        private static RadiationParticleSimulation EnsureInstance()
        {
            if (instance != null) return instance;
            if (!Application.isPlaying)
            {
                return null;
            }
            var go = new GameObject("Radiation Particle Simulation");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<RadiationParticleSimulation>();
            return instance;
        }

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }
            instance = this;
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        private void FixedUpdate() => Step(Time.fixedDeltaTime);

        /// <summary>Один физический шаг всех частиц. Публичный для тестов и пошаговой отладки.</summary>
        public static void Step(float deltaTime)
        {
            if (Active.Count == 0 || deltaTime <= 0f)
            {
                lastStepMilliseconds = 0f;
                lastStepSubsteps = 0;
                return;
            }

            using var scope = StepMarker.Auto();
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            long startBytes = MeasureAllocations ? GC.GetAllocatedBytesForCurrentThread() : 0;
#endif
            StepWatch.Restart();
            // Стены могли сдвинуть мышью в Update: одна синхронизация на шаг,
            // а не по одной на каждую частицу.
            Physics.SyncTransforms();
            int substeps = 0;
            // Обход с конца: удаление частицы переставляет на её место последнюю,
            // которая уже обработана на этом шаге.
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                if (i >= Active.Count) continue;
                RadiationParticle particle = Active[i];
                if (particle == null)
                {
                    int last = Active.Count - 1;
                    Active[i] = Active[last];
                    if (Active[i] != null) Active[i].SimulationIndex = i;
                    Active.RemoveAt(last);
                    continue;
                }
                substeps += particle.Simulate(deltaTime);
            }
            StepWatch.Stop();
            lastStepMilliseconds = (float)StepWatch.Elapsed.TotalMilliseconds;
            lastStepSubsteps = substeps;
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            if (MeasureAllocations) StepAllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - startBytes;
#endif
        }
    }

    /// <summary>
    /// Кэш «коллайдер → интерфейс взаимодействия». Убирает GetComponent из
    /// горячего цикла частиц. Сбрасывается при загрузке сцены.
    /// </summary>
    public static class RadiationColliderCache
    {
        public struct Entry
        {
            public bool Ignored;
            public IRadiationInteraction Interaction;
            public IRadiationVolume Volume;
        }

        private static readonly Dictionary<Collider, Entry> Map = new(256);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Install()
        {
            Map.Clear();
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => Map.Clear();

        /// <summary>Сбросить кэш (после добавления/удаления компонентов взаимодействия в рантайме).</summary>
        public static void Invalidate() => Map.Clear();

        public static void Invalidate(Collider collider)
        {
            if (collider != null) Map.Remove(collider);
        }

        public static Entry Get(Collider collider)
        {
            if (Map.TryGetValue(collider, out Entry entry)) return entry;
            entry = Resolve(collider);
            if (Map.Count > 32768) Map.Clear();
            Map[collider] = entry;
            return entry;
        }

        private static Entry Resolve(Collider collider)
        {
            var entry = new Entry();
            if (collider.GetComponent<RadiationInteractionHandle>() != null || collider.GetComponentInParent<RadiationParticle>() != null)
            {
                entry.Ignored = true;
                return entry;
            }
            // Ближайший по иерархии компонент определяет поведение коллайдера:
            // дочерний коллайдер модели наследует интерфейс корня модели.
            for (Transform t = collider.transform; t != null; t = t.parent)
            {
                if (t.GetComponent(typeof(IRadiationVolume)) is IRadiationVolume volume)
                {
                    entry.Volume = volume;
                    return entry;
                }
                if (t.GetComponent(typeof(IRadiationInteraction)) is IRadiationInteraction interaction)
                {
                    entry.Interaction = interaction;
                    return entry;
                }
            }
            return entry;
        }
    }
}
