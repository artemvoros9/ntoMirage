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
        private static readonly List<TrackedBarrier> TrackedBarriers = new(64);
        private static readonly List<MovedBarrier> MovedBarriers = new(16);
        private static RadiationParticleSimulation instance;
        private static readonly Stopwatch StepWatch = new();
        private static float lastStepMilliseconds;
        private static int lastStepSubsteps;
        private static int activeEmitters;
        private static readonly ProfilerMarker StepMarker = new("Radiation.FixedStep");

        private sealed class TrackedBarrier
        {
            public AttenuatingRadiationBarrier Barrier;
            public Collider Collider;
            public Transform Transform;
            public Matrix4x4 PreviousLocalToWorld;
            public Matrix4x4 PreviousWorldToLocal;
            public Bounds PreviousBounds;
            public bool HasPrevious;
        }

        internal readonly struct MovedBarrier
        {
            public readonly AttenuatingRadiationBarrier Barrier;
            public readonly Collider Collider;
            public readonly BoxCollider BoxCollider;
            public readonly Transform Transform;
            public readonly Matrix4x4 PreviousWorldToLocal;
            public readonly Matrix4x4 CurrentWorldToLocal;
            public readonly Matrix4x4 PreviousToCurrent;
            public readonly Bounds SweptBounds;
            public readonly Bounds CurrentBounds;
            public readonly int LayerBit;
            public readonly bool SupportsClosestPoint;

            public MovedBarrier(
                AttenuatingRadiationBarrier barrier,
                Collider collider,
                Matrix4x4 previousWorldToLocal,
                Matrix4x4 currentWorldToLocal,
                Matrix4x4 previousToCurrent,
                Bounds sweptBounds,
                Bounds currentBounds)
            {
                Barrier = barrier;
                Collider = collider;
                BoxCollider = collider as BoxCollider;
                Transform = collider.transform;
                PreviousWorldToLocal = previousWorldToLocal;
                CurrentWorldToLocal = currentWorldToLocal;
                PreviousToCurrent = previousToCurrent;
                SweptBounds = sweptBounds;
                CurrentBounds = currentBounds;
                LayerBit = 1 << collider.gameObject.layer;
                SupportsClosestPoint = collider is not MeshCollider mesh || mesh.convex;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            Active.Clear();
            TrackedBarriers.Clear();
            MovedBarriers.Clear();
            activeEmitters = 0;
            instance = null;
        }

        internal static void RegisterBarrier(AttenuatingRadiationBarrier barrier)
        {
            if (barrier == null) return;
            for (int i = 0; i < TrackedBarriers.Count; i++)
            {
                if (ReferenceEquals(TrackedBarriers[i].Barrier, barrier)) return;
            }
            TrackedBarriers.Add(new TrackedBarrier
            {
                Barrier = barrier,
                Collider = barrier.GetComponent<Collider>(),
                Transform = barrier.transform,
                HasPrevious = false
            });
        }

        internal static void UnregisterBarrier(AttenuatingRadiationBarrier barrier)
        {
            if (barrier == null) return;
            for (int i = TrackedBarriers.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(TrackedBarriers[i].Barrier, barrier) || TrackedBarriers[i].Barrier == null)
                {
                    TrackedBarriers.RemoveAt(i);
                }
            }
        }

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

        private void LateUpdate()
        {
            // Если пользователь сдвинул преграду в Update (в том числе на паузе
            // или между тиками FixedUpdate), применяем перехват до отрисовки
            // RadiationParticleView (DefaultExecutionOrder 100), чтобы частицы не
            // проскакивали за свинцовую стену даже на один кадр.
            SweepMovedBarriers(syncTransformsIfNeeded: true);
        }

        /// <summary>Один физический шаг всех частиц. Публичный для пошаговой отладки.</summary>
        public static void Step(float deltaTime)
        {
            if (Active.Count == 0 || deltaTime <= 0f)
            {
                UpdateTrackedBarrierPoses();
                lastStepMilliseconds = 0f;
                lastStepSubsteps = 0;
                return;
            }

            using var scope = StepMarker.Auto();
            StepWatch.Restart();
            // Walls may have moved in Update: synchronize once per step,
            // rather than once per particle.
            Physics.SyncTransforms();
            SweepMovedBarriers(syncTransformsIfNeeded: false);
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
        }

        private static void UpdateTrackedBarrierPoses()
        {
            if (TrackedBarriers.Count == 0) return;
            bool synced = false;
            for (int i = TrackedBarriers.Count - 1; i >= 0; i--)
            {
                TrackedBarrier tracked = TrackedBarriers[i];
                if (tracked.Barrier == null)
                {
                    TrackedBarriers.RemoveAt(i);
                    continue;
                }
                if (tracked.Collider == null) tracked.Collider = tracked.Barrier.GetComponent<Collider>();
                if (tracked.Collider == null || !tracked.Collider.enabled || !tracked.Barrier.isActiveAndEnabled)
                {
                    tracked.HasPrevious = false;
                    continue;
                }
                Transform tr = tracked.Transform;
                Matrix4x4 currL2W = tr.localToWorldMatrix;
                if (tracked.HasPrevious && currL2W == tracked.PreviousLocalToWorld) continue;
                if (!synced)
                {
                    Physics.SyncTransforms();
                    synced = true;
                }
                tracked.PreviousLocalToWorld = currL2W;
                tracked.PreviousWorldToLocal = tr.worldToLocalMatrix;
                tracked.PreviousBounds = tracked.Collider.bounds;
                tracked.HasPrevious = true;
            }
        }

        private static void SweepMovedBarriers(bool syncTransformsIfNeeded)
        {
            if (TrackedBarriers.Count == 0) return;
            MovedBarriers.Clear();
            bool synced = !syncTransformsIfNeeded;

            for (int i = TrackedBarriers.Count - 1; i >= 0; i--)
            {
                TrackedBarrier tracked = TrackedBarriers[i];
                if (tracked.Barrier == null)
                {
                    TrackedBarriers.RemoveAt(i);
                    continue;
                }
                if (tracked.Collider == null) tracked.Collider = tracked.Barrier.GetComponent<Collider>();
                if (tracked.Collider == null || !tracked.Collider.enabled || !tracked.Barrier.isActiveAndEnabled)
                {
                    tracked.HasPrevious = false;
                    continue;
                }

                Transform tr = tracked.Transform;
                Matrix4x4 currL2W = tr.localToWorldMatrix;
                if (!tracked.HasPrevious)
                {
                    if (!synced)
                    {
                        Physics.SyncTransforms();
                        synced = true;
                    }
                    tracked.PreviousLocalToWorld = currL2W;
                    tracked.PreviousWorldToLocal = tr.worldToLocalMatrix;
                    tracked.PreviousBounds = tracked.Collider.bounds;
                    tracked.HasPrevious = true;
                    continue;
                }

                if (currL2W == tracked.PreviousLocalToWorld) continue;

                if (!synced)
                {
                    Physics.SyncTransforms();
                    synced = true;
                }

                Matrix4x4 currW2L = tr.worldToLocalMatrix;
                Bounds currBounds = tracked.Collider.bounds;

                if (Active.Count > 0 && Mathf.Abs(currL2W.determinant) > 1e-12f && Mathf.Abs(tracked.PreviousLocalToWorld.determinant) > 1e-12f)
                {
                    Bounds swept = tracked.PreviousBounds;
                    swept.Encapsulate(currBounds);
                    // Если преграда поворачивалась или масштабировалась, углы
                    // описывают дугу за пределами линейного объединения двух AABB.
                    if (!SameLinearBasis(tracked.PreviousLocalToWorld, currL2W))
                    {
                        float margin = 0.5f * Mathf.Max(tracked.PreviousBounds.extents.magnitude, currBounds.extents.magnitude);
                        swept.Expand(margin * 2f);
                    }
                    Matrix4x4 prevToCurr = currL2W * tracked.PreviousWorldToLocal;
                    MovedBarriers.Add(new MovedBarrier(
                        tracked.Barrier,
                        tracked.Collider,
                        tracked.PreviousWorldToLocal,
                        currW2L,
                        prevToCurr,
                        swept,
                        currBounds));
                }

                tracked.PreviousLocalToWorld = currL2W;
                tracked.PreviousWorldToLocal = currW2L;
                tracked.PreviousBounds = currBounds;
            }

            if (MovedBarriers.Count == 0 || Active.Count == 0) return;

            for (int i = Active.Count - 1; i >= 0; i--)
            {
                if (i >= Active.Count) continue;
                RadiationParticle particle = Active[i];
                if (particle == null) continue;
                particle.HandleMovedBarriers(MovedBarriers);
            }
            MovedBarriers.Clear();
        }

        private static bool SameLinearBasis(in Matrix4x4 a, in Matrix4x4 b)
        {
            const float eps = 1e-5f;
            return Mathf.Abs(a.m00 - b.m00) <= eps && Mathf.Abs(a.m01 - b.m01) <= eps && Mathf.Abs(a.m02 - b.m02) <= eps &&
                   Mathf.Abs(a.m10 - b.m10) <= eps && Mathf.Abs(a.m11 - b.m11) <= eps && Mathf.Abs(a.m12 - b.m12) <= eps &&
                   Mathf.Abs(a.m20 - b.m20) <= eps && Mathf.Abs(a.m21 - b.m21) <= eps && Mathf.Abs(a.m22 - b.m22) <= eps;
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
