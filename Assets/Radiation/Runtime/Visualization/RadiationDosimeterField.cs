using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RadiationSimulation
{
    /// <summary>Configurable grid of physical dose-monitoring spheres.</summary>
    public sealed class RadiationDosimeterField : MonoBehaviour, IGlobalInspectable
    {
        [SerializeField, Min(0.01f)] private float sphereSize = 0.18f;
        [SerializeField, Min(0.01f)] private float spacing = 0.75f;
        [SerializeField] private Vector3 gridSize = new Vector3(10f, 5f, 10f);
        [SerializeField] private Vector3 gridCenter;
        [SerializeField] private bool useGrid = true;
        [SerializeField, Min(1)] private int dosimeterCount = 81;
        [SerializeField, Min(1)] private int maximumDosimeters = 100000;
        [SerializeField, Min(0.0001f)] private float doseToRed = 10f;
        [SerializeField, Min(0.01f)] private float colorSmoothTime = 0.25f;
        [SerializeField] private Gradient doseGradient;
        [SerializeField] private Material sphereMaterial;
        [SerializeField, Tooltip("Инстансинг одночастной модели дозиметра для непрозрачного градиента.")]
        private bool instanceDefaultSpheres = true;
        [SerializeField, Tooltip("При отсутствии ссылки используется Resources/DosimeterInstanced.")]
        private Shader instancedSphereShader;
        [SerializeField, Tooltip("Если не назначен, используется Resources/Dosimeter.")]
        private GameObject dosimeterPrefab;
        [SerializeField, Tooltip("Путь от корня модели до дочернего объекта с Renderer. Пусто — Renderer корня или первый дочерний Renderer.")]
        private string colorTargetPath = "";
        [SerializeField, Tooltip("Необязательно: выберите дочерний Transform внутри prefab вместо указания пути.")]
        private Transform colorTarget;
        private readonly List<RadiationDosimeter> dosimeters = new();
        private readonly List<float> displayedDose = new();
        private readonly List<float> colorVelocity = new();
        private readonly List<Renderer> renderers = new();
        private readonly List<Color> displayedColors = new();
        private Mesh instanceMesh;
        private Material instanceMaterial;
        private MaterialPropertyBlock instancePropertyBlock;
        private bool useInstancedVisuals;
        private const int BatchSize = 128;
        private float colorElapsed;
        private int colorFrames = 3;
        // DrawMeshInstanced submissions are frame-local; cache the expensive
        // per-dosimeter matrices/colors and rebuild them only when needed.
        private bool instancedVisualsDirty = true;
        private readonly List<Matrix4x4[]> cachedMatrices = new();
        private readonly List<Vector4[]> cachedColors = new();
        private readonly List<Vector4[]> cachedEmissions = new();
        private readonly List<int> cachedBatchCounts = new();
        private readonly List<MaterialPropertyBlock> cachedBatchProperties = new();
        private GameObject builtPrefab;
        private bool forceRecreate;
        private RadiationDosimeter selectedDosimeter;
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        public int Count => dosimeters.Count;
        public int DosimeterCount => dosimeterCount;
        public float SphereSize => sphereSize;
        public float Spacing => spacing;
        public Vector3 GridSize => gridSize;
        public Vector3 GridCenter => gridCenter;
        public bool UseGrid => useGrid;
        public float DoseToRed => doseToRed;
        public float ColorSmoothTime => colorSmoothTime;
        public GameObject DosimeterPrefab => dosimeterPrefab;
        public string ColorTargetPath => colorTargetPath;
        public Transform ColorTarget => colorTarget;
        public string GlobalPanelTitle => "ПОЛЕ ДОЗИМЕТРОВ";
        public string InspectorTitle => "Поле дозиметров";
        public string InspectorSummary => $"Сфер: {Count} · размер {sphereSize:0.00} · шаг {spacing:0.00}";
        public int InspectorOrder => 2;
        public InspectableRole SelectionRole => InspectableRole.Standalone;
        public bool CanBeSelected => false;
        public void DescribeProperties(List<InspectField> fields)
        {
            fields.Add(InspectField.Info(InspectorSummary));
            fields.Add(InspectField.IntSlider(1, "Количество", dosimeterCount, 1, Mathf.Min(1000, maximumDosimeters), "Располагаются в пределах поля."));
            fields.Add(InspectField.Slider(2, "Диаметр", sphereSize, .01f, 2f, "0.00", ""));
            fields.Add(InspectField.Slider(3, "Расстояние", spacing, .05f, 10f, "0.00", ""));
            fields.Add(InspectField.Slider(4, "Порог покраснения", doseToRed, .0001f, 100f, "0.0000", ""));
            fields.Add(InspectField.Button(5, "Сбросить дозу поля"));
        }
        public void ApplyProperties(in InspectData data)
        {
            switch (data.PropertyId)
            {
                case 1: Configure(data.AsInt, sphereSize, spacing); break;
                case 2: Configure(dosimeterCount, data.Value, spacing); break;
                case 3: Configure(dosimeterCount, sphereSize, data.Value); break;
                case 4:
                    doseToRed = Mathf.Max(.0001f, data.Value);
                    foreach (var dosimeter in dosimeters)
                        if (dosimeter != null) dosimeter.Configure(doseToRed, dosimeter.Selectable);
                    break;
                case 5: ResetDose(); break;
            }
        }

        public void ConfigureVisuals(GameObject prefab, Transform target, string path)
        {
            if (target != null && (prefab == null || !target.IsChildOf(prefab.transform)))
            {
                Debug.LogWarning("Цветовой объект должен принадлежать prefab дозиметра.", this);
                return;
            }
            path ??= "";
            if (dosimeterPrefab == prefab && colorTarget == target && colorTargetPath == path) return;
            dosimeterPrefab = prefab;
            colorTarget = target;
            colorTargetPath = path;
            forceRecreate = true;
            Rebuild();
        }

        private Renderer ResolveColorRenderer(Transform root)
        {
            Transform target = null;
            if (dosimeterPrefab != null && colorTarget != null && colorTarget.IsChildOf(dosimeterPrefab.transform))
            {
                string relativePath = RelativePath(dosimeterPrefab.transform, colorTarget);
                target = relativePath.Length == 0 ? root : root.Find(relativePath);
            }
            if (target == null && !string.IsNullOrWhiteSpace(colorTargetPath))
                target = root.Find(colorTargetPath.Trim());
            if (target != null)
            {
                Renderer selected = target.GetComponent<Renderer>();
                if (selected != null) return selected;
            }
            return root.GetComponent<Renderer>() ?? root.GetComponentInChildren<Renderer>(true);
        }

        private static string RelativePath(Transform root, Transform child)
        {
            if (child == root) return "";
            var names = new List<string>();
            for (Transform current = child; current != null && current != root; current = current.parent)
                names.Add(current.name);
            names.Reverse();
            return string.Join("/", names);
        }
        public void Configure(int newCount, float newSize, float newSpacing)
        {
            newCount = Mathf.Clamp(newCount, 1, maximumDosimeters);
            newSize = Mathf.Max(.01f, newSize);
            newSpacing = Mathf.Max(.01f, newSpacing);
            if (dosimeterCount == newCount && sphereSize == newSize && spacing == newSpacing) return;
            dosimeterCount = newCount;
            sphereSize = newSize;
            spacing = newSpacing;
            Rebuild();
        }

        public void ConfigureGrid(Vector3 newGridSize, Vector3 center, float newSpacing, float newSize)
        {
            gridSize = new Vector3(Mathf.Max(.01f, newGridSize.x), .01f, Mathf.Max(.01f, newGridSize.z));
            gridCenter = center;
            spacing = Mathf.Max(.01f, newSpacing);
            sphereSize = Mathf.Max(.01f, newSize);
            SnapToDemoFloor();
            Rebuild();
        }

        public void ConfigureCount(int newCount)
        {
            dosimeterCount = Mathf.Clamp(newCount, 1, maximumDosimeters);
            Rebuild();
        }

        public void ConfigureAdvanced(Vector3 center, bool grid, float newDoseToRed, float smoothTime)
        {
            gridCenter = center;
            useGrid = grid;
            doseToRed = Mathf.Max(.0001f, newDoseToRed);
            colorSmoothTime = Mathf.Max(.01f, smoothTime);
            Rebuild();
        }
        private void Reset()
        {
            var g = new Gradient();
            g.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(.05f, .25f, 1f), 0f),
                    new GradientColorKey(Color.cyan, .3f),
                    new GradientColorKey(Color.yellow, .65f),
                    new GradientColorKey(Color.red, 1f)
                },
                new[]
                {
                    new GradientAlphaKey(1f, 0f),
                    new GradientAlphaKey(1f, 1f)
                });
            doseGradient = g;
        }
        private void Start()
        {
            SnapToDemoFloor();
            CacheExistingDosimeters();
            if (dosimeters.Count == 0 || dosimeterPrefab != null) Rebuild();
            else ClampDosimetersToDemoFloor();
        }

        private void OnDestroy()
        {
            foreach (var dosimeter in dosimeters)
                if (dosimeter != null) dosimeter.SelectionChanged -= OnDosimeterSelection;
            if (instanceMaterial != null) Destroy(instanceMaterial);
        }

        private void OnDisable()
        {
            if (!useInstancedVisuals) return;
            foreach (Renderer renderer in renderers)
                if (renderer != null) renderer.enabled = true;
        }

        private void OnEnable()
        {
            if (!useInstancedVisuals) return;
            for (int i = 0; i < dosimeters.Count; i++)
                if (renderers[i] != null) renderers[i].enabled = dosimeters[i] == selectedDosimeter;
        }

        // The sandbox controller selects a physical dosimeter; leave its renderer
        // enabled so SelectionHighlight can copy the original mesh and material.
        private void OnDosimeterSelection(RadiationDosimeter dosimeter, bool selected)
        {
            SetSelectedDosimeter(selected ? dosimeter : null);
        }

        private void SetSelectedDosimeter(RadiationDosimeter dosimeter)
        {
            if (!useInstancedVisuals) return;
            int previous = dosimeters.IndexOf(selectedDosimeter);
            if (previous >= 0 && renderers[previous] != null) renderers[previous].enabled = false;
            selectedDosimeter = dosimeter;
            instancedVisualsDirty = true;
            int index = dosimeters.IndexOf(dosimeter);
            if (index >= 0 && renderers[index] != null) renderers[index].enabled = true;
        }

        private void ConfigureInstancing()
        {
            useInstancedVisuals = false;
            cachedMatrices.Clear();
            cachedColors.Clear();
            cachedEmissions.Clear();
            cachedBatchCounts.Clear();
            cachedBatchProperties.Clear();
            instancedVisualsDirty = true;
            if (instanceMaterial != null)
            {
                if (Application.isPlaying) Destroy(instanceMaterial);
                else DestroyImmediate(instanceMaterial);
                instanceMaterial = null;
            }
            if (!instanceDefaultSpheres || !SystemInfo.supportsInstancing || dosimeterPrefab == null) return;
            // The experimental opaque pass cannot reproduce translucent gradients.
            // Preserve the original Renderer whenever alpha varies from fully opaque.
            if (doseGradient != null)
                foreach (GradientAlphaKey key in doseGradient.alphaKeys)
                    if (key.alpha < 0.999f) return;
            Renderer[] modelRenderers = dosimeterPrefab.GetComponentsInChildren<Renderer>(true);
            if (modelRenderers.Length != 1 || modelRenderers[0] is not MeshRenderer ||
                !modelRenderers[0].TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null ||
                filter.sharedMesh.subMeshCount != 1) return;
            Shader shader = instancedSphereShader != null ? instancedSphereShader : Resources.Load<Shader>("DosimeterInstanced");
            if (shader == null || shader.name != "Radiation/Dosimeter Instanced" || !shader.isSupported) return;
            instanceMaterial = new Material(shader) { enableInstancing = true, hideFlags = HideFlags.DontSave };
            instanceMesh = filter.sharedMesh;
            useInstancedVisuals = true;
        }

        private void SnapToDemoFloor()
        {
            GameObject floor = GameObject.Find("Demo Floor");
            if (floor == null) return;
            Bounds bounds = new Bounds(floor.transform.position, Vector3.one);
            Collider collider = floor.GetComponent<Collider>();
            Renderer renderer = floor.GetComponent<Renderer>();
            if (collider != null) bounds = collider.bounds;
            else if (renderer != null) bounds = renderer.bounds;
            Vector3 worldCenter = transform.TransformPoint(gridCenter);
            // The grid specifies X/Z only; the actual height depends on each model's geometry.
            worldCenter.y = bounds.max.y;
            gridCenter = transform.InverseTransformPoint(worldCenter);
        }
        private void ClampDosimetersToDemoFloor()
        {
            GameObject floor = GameObject.Find("Demo Floor");
            if (floor == null) return;
            Collider floorCollider = floor.GetComponent<Collider>();
            Renderer floorRenderer = floor.GetComponent<Renderer>();
            Bounds bounds = floorCollider != null ? floorCollider.bounds : floorRenderer != null ? floorRenderer.bounds : new Bounds(floor.transform.position, Vector3.one);
            float margin = Mathf.Max(0.01f, sphereSize * .5f);
            float minX = bounds.min.x + margin, maxX = bounds.max.x - margin;
            float minZ = bounds.min.z + margin, maxZ = bounds.max.z - margin;
            for (int i = 0; i < dosimeters.Count; i++)
            {
                if (dosimeters[i] == null) continue;
                Transform root = dosimeters[i].transform;
                Vector3 position = root.position;
                position.x = Mathf.Clamp(position.x, minX, maxX);
                position.z = Mathf.Clamp(position.z, minZ, maxZ);
                root.position = position;
                PlaceOnFloor(root, bounds.max.y);
            }
        }

        private static void PlaceOnDemoFloor(Transform root)
        {
            GameObject floor = GameObject.Find("Demo Floor");
            if (floor == null) return;
            Renderer floorRenderer = floor.GetComponent<Renderer>();
            Collider floorCollider = floor.GetComponent<Collider>();
            float height = floorCollider != null ? floorCollider.bounds.max.y
                : floorRenderer != null ? floorRenderer.bounds.max.y : floor.transform.position.y;
            PlaceOnFloor(root, height);
        }

        private static void PlaceOnFloor(Transform root, float floorHeight)
        {
            // Align the lowest point of the actual model, not its pivot or a size slider.
            // Ignore particle-trigger colliders: they may deliberately extend beyond the mesh.
            Renderer[] meshes = root.GetComponentsInChildren<Renderer>(true);
            float bottom = float.PositiveInfinity;
            foreach (Renderer mesh in meshes)
                if (mesh != null) bottom = Mathf.Min(bottom, mesh.bounds.min.y);
            if (float.IsPositiveInfinity(bottom))
            {
                Collider[] colliders = root.GetComponentsInChildren<Collider>(true);
                foreach (Collider collider in colliders)
                    if (collider != null && !collider.isTrigger)
                        bottom = Mathf.Min(bottom, collider.bounds.min.y);
            }
            if (!float.IsPositiveInfinity(bottom))
                root.position += Vector3.up * (floorHeight - bottom);
        }

        private void CacheExistingDosimeters()
        {
            ClearReceivers();
            for (int i = 0; i < transform.childCount; i++)
            {
                Transform child = transform.GetChild(i);
                RadiationDosimeter dosimeter = child.GetComponent<RadiationDosimeter>();
                Renderer renderer = ResolveColorRenderer(child);
                if (dosimeter == null) continue;
                dosimeter.Configure(doseToRed, dosimeter.Selectable);
                Track(dosimeter, renderer);
            }
        }

        private void Track(RadiationDosimeter dosimeter, Renderer renderer)
        {
            dosimeters.Add(dosimeter);
            dosimeter.SelectionChanged += OnDosimeterSelection;
            displayedDose.Add(0f);
            colorVelocity.Add(0f);
            displayedColors.Add(doseGradient != null ? doseGradient.Evaluate(0f) : Color.blue);
            renderers.Add(renderer);
        }

        private void RetireReceiver(GameObject child)
        {
            if (child == null) return;
            child.SetActive(false);
            child.transform.SetParent(null);
            if (Application.isPlaying) Destroy(child);
            else DestroyImmediate(child);
        }

        private void ClearReceivers()
        {
            foreach (var dosimeter in dosimeters)
                if (dosimeter != null) dosimeter.SelectionChanged -= OnDosimeterSelection;
            dosimeters.Clear(); displayedDose.Clear(); colorVelocity.Clear(); displayedColors.Clear(); renderers.Clear();
            colorFrames = 3;
            colorElapsed = 0f;
            instancedVisualsDirty = true;
        }

        private void Update()
        {
            colorElapsed += Time.unscaledDeltaTime;
            bool refresh = ++colorFrames >= 4;
            bool valuesChanged = false;
            if (refresh)
            {
                for (int i = 0; i < dosimeters.Count; i++)
                {
                    Color previous = displayedColors[i];
                    displayedColors[i] = UpdateDisplayedColor(i, colorElapsed);
                    valuesChanged |= displayedColors[i] != previous;
                }
                colorElapsed = 0f;
                colorFrames = 0;
            }
            if (useInstancedVisuals)
            {
                if (valuesChanged) instancedVisualsDirty = true;
                // DrawMeshInstanced is frame-local, so it must be submitted each
                // frame; color/matrix preparation is still throttled below.
                UpdateInstancedVisuals();
                return;
            }
            if (!refresh) return;
            for (int i = 0; i < dosimeters.Count; i++)
            {
                if (dosimeters[i] == null || renderers[i] == null) continue;
                if (instancePropertyBlock == null) instancePropertyBlock = new MaterialPropertyBlock();
                instancePropertyBlock.Clear();
                renderers[i].GetPropertyBlock(instancePropertyBlock);
                SetColorProperties(instancePropertyBlock, displayedColors[i], displayedDose[i]);
                renderers[i].SetPropertyBlock(instancePropertyBlock);
            }
        }

        private Color UpdateDisplayedColor(int index, float elapsed)
        {
            float normalized = dosimeters[index] == null ? 0f : Mathf.Clamp01(dosimeters[index].Dose / dosimeters[index].DoseToRed);
            float velocity = colorVelocity[index];
            displayedDose[index] = Mathf.SmoothDamp(displayedDose[index], normalized, ref velocity, colorSmoothTime, Mathf.Infinity, elapsed);
            colorVelocity[index] = velocity;
            return doseGradient != null
                ? doseGradient.Evaluate(displayedDose[index])
                : Color.Lerp(Color.blue, Color.red, displayedDose[index]);
        }

        private static void SetColorProperties(MaterialPropertyBlock block, Color color, float dose)
        {
            block.SetColor(ColorId, color);
            block.SetColor(BaseColorId, color);
            block.SetColor(EmissionColorId, color * (.15f + dose * 1.5f));
        }

        private void UpdateInstancedVisuals()
        {
            if (instanceMesh == null || instanceMaterial == null) return;
            if (!instancedVisualsDirty && cachedBatchCounts.Count > 0)
            {
                for (int batch = 0; batch < cachedBatchCounts.Count; batch++)
                    DrawInstanceBatch(cachedBatchCounts[batch], cachedMatrices[batch], cachedColors[batch], cachedEmissions[batch], cachedBatchProperties[batch]);
                return;
            }
            cachedBatchCounts.Clear();
            int batchIndex = 0;
            EnsureBatch(batchIndex);
            int count = 0;
            Matrix4x4[] matrices = cachedMatrices[batchIndex];
            Vector4[] colors = cachedColors[batchIndex];
            Vector4[] emissions = cachedEmissions[batchIndex];
            for (int i = 0; i < dosimeters.Count; i++)
            {
                RadiationDosimeter dosimeter = dosimeters[i];
                Renderer renderer = renderers[i];
                if (dosimeter == null || renderer == null || !dosimeter.gameObject.activeInHierarchy) continue;
                Color color = displayedColors[i];
                if (dosimeter == selectedDosimeter)
                {
                    // SelectionHighlight reads the original renderer, so keep its
                    // material and color alive while excluding it from the batch.
                    if (instancePropertyBlock == null) instancePropertyBlock = new MaterialPropertyBlock();
                    instancePropertyBlock.Clear();
                    renderer.GetPropertyBlock(instancePropertyBlock);
                    SetColorProperties(instancePropertyBlock, color, displayedDose[i]);
                    renderer.SetPropertyBlock(instancePropertyBlock);
                    continue;
                }
                matrices[count] = renderer.localToWorldMatrix;
                colors[count] = color;
                emissions[count] = color * (.15f + displayedDose[i] * 1.5f);
                count++;
                if (count == matrices.Length)
                {
                    cachedBatchCounts.Add(count);
                    batchIndex++;
                    EnsureBatch(batchIndex);
                    matrices = cachedMatrices[batchIndex];
                    colors = cachedColors[batchIndex];
                    emissions = cachedEmissions[batchIndex];
                    count = 0;
                }
            }
            if (count != 0) cachedBatchCounts.Add(count);
            // Keep the spare batch for reuse: exact multiples previously allocated
            // and discarded three arrays on every color refresh.
            instancedVisualsDirty = false;
            for (int batch = 0; batch < cachedBatchCounts.Count; batch++)
                DrawInstanceBatch(cachedBatchCounts[batch], cachedMatrices[batch], cachedColors[batch], cachedEmissions[batch], cachedBatchProperties[batch], true);
        }

        private void EnsureBatch(int index)
        {
            while (cachedMatrices.Count <= index)
            {
                cachedMatrices.Add(new Matrix4x4[BatchSize]);
                cachedColors.Add(new Vector4[BatchSize]);
                cachedEmissions.Add(new Vector4[BatchSize]);
                cachedBatchProperties.Add(new MaterialPropertyBlock());
            }
        }

        private void DrawInstanceBatch(int count, Matrix4x4[] matrices, Vector4[] colors, Vector4[] emissions,
            MaterialPropertyBlock properties, bool refresh = false)
        {
            // Property blocks persist between frames. Upload arrays only when
            // colors change, not on every frame-local draw submission.
            if (refresh)
            {
                properties.SetVectorArray(ColorId, colors);
                properties.SetVectorArray(BaseColorId, colors);
                properties.SetVectorArray(EmissionColorId, emissions);
            }
            Graphics.DrawMeshInstanced(instanceMesh, 0, instanceMaterial, matrices, count, properties,
                ShadowCastingMode.Off, false, gameObject.layer, null, LightProbeUsage.Off);
        }
        public void ResetDose()
        {
            foreach (var d in dosimeters)
            {
                if (d != null)
                {
                    d.ResetDose();
                }
            }
        }
        public void Rebuild()
        {
            if (dosimeterPrefab == null) dosimeterPrefab = Resources.Load<GameObject>("Dosimeter");
            if (dosimeterPrefab == null)
            {
                Debug.LogError("Назначьте модель Dosimeter.prefab.", this);
                return;
            }
            // Slider edits reuse existing receivers instead of destroying the entire
            // field (and its physics shapes) on every mouse movement.
            var reusable = new List<GameObject>(dosimeters.Count);
            bool reuse = !forceRecreate && builtPrefab == dosimeterPrefab;
            ClearReceivers();
            for (int i = 0; i < transform.childCount; i++)
            {
                GameObject child = transform.GetChild(i).gameObject;
                if (child.GetComponent<RadiationDosimeter>() != null) reusable.Add(child);
            }
            if (!reuse)
            {
                foreach (GameObject child in reusable) RetireReceiver(child);
                reusable.Clear();
            }
            builtPrefab = dosimeterPrefab;
            forceRecreate = false;
            SnapToDemoFloor();
            selectedDosimeter = null;
            instanceMesh = null;
            ConfigureInstancing();
            int xCount = Mathf.Max(1, Mathf.FloorToInt(gridSize.x / spacing) + 1);
            int yCount = 1;
            int zCount = Mathf.Max(1, Mathf.FloorToInt(gridSize.z / spacing) + 1);
            int gridCount = xCount * yCount * zCount;
            int count = Mathf.Min(maximumDosimeters, Mathf.Min(dosimeterCount, gridCount));
            Vector3 origin = gridCenter - new Vector3((xCount - 1) * spacing, 0f, (zCount - 1) * spacing) * .5f;

            // Start filling the field at its centre instead of at the first
            // corner of the full grid. This keeps a smaller dosimeter set
            // centred on the object rather than clustering along one edge.
            var cells = new List<Vector2Int>(gridCount);
            float centerX = (xCount - 1) * .5f;
            float centerZ = (zCount - 1) * .5f;
            for (int z = 0; z < zCount; z++)
                for (int x = 0; x < xCount; x++)
                    cells.Add(new Vector2Int(x, z));
            cells.Sort((a, b) =>
            {
                float aDistance = (a.x - centerX) * (a.x - centerX) + (a.y - centerZ) * (a.y - centerZ);
                float bDistance = (b.x - centerX) * (b.x - centerX) + (b.y - centerZ) * (b.y - centerZ);
                return aDistance.CompareTo(bDistance);
            });

            GameObject floor = GameObject.Find("Demo Floor");
            Collider floorCollider = floor != null ? floor.GetComponent<Collider>() : null;
            Renderer floorRenderer = floor != null ? floor.GetComponent<Renderer>() : null;
            float floorHeight = floorCollider != null ? floorCollider.bounds.max.y
                : floorRenderer != null ? floorRenderer.bounds.max.y : floor != null ? floor.transform.position.y : 0f;
            for (int i = 0; i < count; i++)
            {
                int x = cells[i].x;
                int z = cells[i].y;
                GameObject go;
                if (reuse && i < reusable.Count)
                {
                    go = reusable[i];
                    go.SetActive(true);
                }
                else
                {
                    go = Instantiate(dosimeterPrefab, transform);
                }
                go.name = $"Dosimeter_{i:000}";
                go.transform.SetParent(transform, false);
                go.transform.localPosition = useGrid
                    ? origin + new Vector3(x * spacing, 0f, z * spacing)
                    : gridCenter;
                go.transform.localScale = dosimeterPrefab.transform.localScale * sphereSize;
                Renderer colorRenderer = ResolveColorRenderer(go.transform);
                if (sphereMaterial != null && colorRenderer != null)
                    colorRenderer.sharedMaterial = sphereMaterial;

                // The receiver and its collider stay on the instance root so particle
                // intersections work even when only the visual mesh is nested.
                if (go.GetComponent<Collider>() == null) go.AddComponent<SphereCollider>();
                var d = go.GetComponent<RadiationDosimeter>();
                if (d == null) d = go.AddComponent<RadiationDosimeter>();
                d.Configure(doseToRed);
                Track(d, colorRenderer);
                PlaceOnFloor(go.transform, floorHeight);
                if (useInstancedVisuals && instanceMesh != null && colorRenderer != null)
                    colorRenderer.enabled = false;
            }
            if (reuse)
                for (int i = count; i < reusable.Count; i++)
                    RetireReceiver(reusable[i]);
        }
        private void OnValidate()
        {
            sphereSize = Mathf.Max(.01f, sphereSize);
            spacing = Mathf.Max(.01f, spacing);
            gridSize = new Vector3(
                Mathf.Max(.01f, gridSize.x),
                Mathf.Max(.01f, gridSize.y),
                Mathf.Max(.01f, gridSize.z));
            maximumDosimeters = Mathf.Max(1, maximumDosimeters);
            dosimeterCount = Mathf.Clamp(dosimeterCount, 1, maximumDosimeters);
            doseToRed = Mathf.Max(.0001f, doseToRed);
        }
    }
}
