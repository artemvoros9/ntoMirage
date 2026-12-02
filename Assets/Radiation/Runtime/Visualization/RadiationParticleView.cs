using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RadiationSimulation
{
    /// <summary>Draws the live simulation snapshot; individual particle prefabs need no active Renderer.</summary>
    [DefaultExecutionOrder(100)]
    public sealed class RadiationParticleView : MonoBehaviour
    {
        // Must match ParticleInstanced.shader and its platform instancing limit.
        private const int BatchSize = 128;
        private static readonly int ColorId = Shader.PropertyToID("_ParticleColor");
        private readonly Dictionary<RadiationParticle, Mesh> prefabMeshes = new();
        // Mesh bounds are immutable for a shared mesh. Cache the largest dimension
        // once instead of reading bounds and calculating it for every particle.
        private readonly Dictionary<Mesh, MeshMetrics> meshMetrics = new();
        private readonly Dictionary<(Mesh mesh, int layer), Batch> batches = new();

        private readonly struct MeshMetrics
        {
            public readonly Vector3 Center;
            public readonly float Diameter;
            public MeshMetrics(Bounds bounds)
            {
                Center = bounds.center;
                Diameter = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            }
        }
        private RadiationParticleModels particleModels;
        private readonly Dictionary<RadiationParticle, TrailRenderer> gammaTrails = new();
        private Material material;
        private readonly Stack<TrailRenderer> trailPool = new();
        private const int MaxPooledTrails = 512;
        private static RadiationParticleView instance;
        private bool supportsInstancing;

        private sealed class Batch
        {
            public readonly Matrix4x4[] Matrices = new Matrix4x4[BatchSize];
            public readonly Vector4[] Colors = new Vector4[BatchSize];
            public readonly MaterialPropertyBlock Properties = new();
            public int Count;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void CreateView()
        {
            var view = new GameObject("Radiation Particle View");
            DontDestroyOnLoad(view);
            view.AddComponent<RadiationParticleView>();
        }

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }
            instance = this;
            DontDestroyOnLoad(gameObject);
            RadiationSimulationEvents.ParticleDespawned += OnParticleDespawned;
            // Нативная проверка поддержки инстансинга постоянна в рамках сессии:
            // кэшируем её, чтобы не вызывать SystemInfo на каждую частицу каждый кадр.
            supportsInstancing = SystemInfo.supportsInstancing;
            particleModels = Resources.Load<RadiationParticleModels>("ParticleModels");
            Shader shader = Resources.Load<Shader>("ParticleInstanced");
            if (shader != null) material = new Material(shader) { enableInstancing = true };
            else Debug.LogError("Missing Resources/ParticleInstanced shader.", this);
        }

        private void OnDestroy()
        {
            RadiationSimulationEvents.ParticleDespawned -= OnParticleDespawned;
            foreach (TrailRenderer trail in gammaTrails.Values)
                if (trail != null) Destroy(trail.gameObject);
            foreach (TrailRenderer trail in trailPool)
                if (trail != null) Destroy(trail.gameObject);
            gammaTrails.Clear();
            trailPool.Clear();
            if (instance == this) instance = null;
            if (material != null) Destroy(material);
        }

        private void OnParticleDespawned(RadiationParticle particle)
        {
            if (particle == null || !gammaTrails.TryGetValue(particle, out TrailRenderer trail)) return;
            gammaTrails.Remove(particle);
            if (trail == null) return;
            trail.Clear();
            trail.gameObject.SetActive(false);
            if (trailPool.Count < MaxPooledTrails) trailPool.Push(trail);
            else Destroy(trail.gameObject);
        }

        private TrailRenderer AcquireGammaTrail(RadiationSource source)
        {
            TrailRenderer trail;
            if (trailPool.Count > 0)
            {
                trail = trailPool.Pop();
                trail.gameObject.SetActive(true);
            }
            else
            {
                var trailObject = new GameObject("Gamma Trail");
                trail = trailObject.AddComponent<TrailRenderer>();
            }
            trail.time = 0.35f;
            trail.minVertexDistance = 0.01f;
            trail.widthMultiplier = Mathf.Max(source.MinParticleSize, 0.0125f);
            trail.material = material;
            trail.startColor = new Color(1f, .92f, .18f, 0.9f);
            trail.endColor = new Color(1f, .65f, .05f, 0f);
            trail.Clear();
            return trail;
        }

        private void LateUpdate()
        {
            if (material == null) return;
            var particles = RadiationParticleSimulation.ActiveParticles;
            for (int i = 0; i < particles.Count; i++)
            {
                RadiationParticle particle = particles[i];
                if (particle == null || particle.Source == null) continue;
                RadiationSource source = particle.Source;
                if (particle.ParticleType == RadiationParticleType.Gamma)
                {
                    if (!gammaTrails.TryGetValue(particle, out TrailRenderer trail))
                    {
                        trail = AcquireGammaTrail(source);
                        gammaTrails.Add(particle, trail);
                    }
                    trail.transform.position = particle.Position;
                    continue;
                }
                RadiationParticle prefab = source.ParticlePrefab;
                if (prefab == null) continue;
                Mesh mesh = particleModels != null ? particleModels.For(particle.ParticleType) : null;
                if (mesh == null && !prefabMeshes.TryGetValue(prefab, out mesh))
                {
                    var filter = prefab.GetComponentInChildren<MeshFilter>(true);
                    mesh = filter != null ? filter.sharedMesh : null;
                    prefabMeshes.Add(prefab, mesh);
                }
                if (mesh == null) continue;
                var key = (mesh, prefab.gameObject.layer);
                if (!batches.TryGetValue(key, out Batch batch))
                    batches.Add(key, batch = new Batch());

                float alpha = particle.IntensityRatio;
                if (alpha <= 0f) continue;
                float size = Mathf.Lerp(source.MinParticleSize, source.MaxParticleSize, alpha);
                // Keep the model's original appearance; only intensity controls opacity.
                Color color = new Color(.178257f, .906332f, .087915f, alpha);
                // Mesh bounds are immutable at runtime; avoid a bounds lookup and
                // three max operations for every visible particle every frame.
                if (!meshMetrics.TryGetValue(mesh, out MeshMetrics metrics))
                {
                    metrics = new MeshMetrics(mesh.bounds);
                    meshMetrics.Add(mesh, metrics);
                }
                float scale = size / Mathf.Max(.0001f, metrics.Diameter);
                Matrix4x4 matrix = Matrix4x4.TRS(particle.Position - metrics.Center * scale, Quaternion.identity, Vector3.one * scale);
                if (!supportsInstancing)
                {
                    batch.Properties.SetColor(ColorId, color);
                    Graphics.DrawMesh(mesh, matrix, material, key.layer, null, 0, batch.Properties,
                        ShadowCastingMode.Off, false, null, LightProbeUsage.Off);
                    continue;
                }
                batch.Matrices[batch.Count] = matrix;
                batch.Colors[batch.Count++] = color;
                if (batch.Count == BatchSize) Flush(mesh, key.layer, batch);
            }
            foreach (var entry in batches)
                if (entry.Value.Count > 0) Flush(entry.Key.mesh, entry.Key.layer, entry.Value);
        }

        private void Flush(Mesh mesh, int layer, Batch batch)
        {
            batch.Properties.SetVectorArray(ColorId, batch.Colors);
            Graphics.DrawMeshInstanced(mesh, 0, material, batch.Matrices, batch.Count, batch.Properties,
                ShadowCastingMode.Off, false, layer, null, LightProbeUsage.Off);
            batch.Count = 0;
        }
    }
}
