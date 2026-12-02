using System;
using System.Collections.Generic;
using Process = System.Diagnostics.Process;
using Debug = UnityEngine.Debug;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace RadiationSimulation
{
    /// <summary>Runtime sandbox UI, selection and XZ dragging. Deliberately self-contained.</summary>
    public sealed class RadiationSandboxController : MonoBehaviour
    {
        private static readonly Color SelectionColor = new Color(0.15f, 0.9f, 1f, 0.95f);
        private static RadiationSandboxController instance;
        private Component selectedObject;
        private GameObject selectionMarker;
        private ISelectionAware outlinedSelection;
        private IGlobalInspectable globalInspector;
        private IRadiationTelemetry telemetry;
        // Camera navigation is intentionally disabled: all scenarios use a fixed view.
        [SerializeField] private RadiationPrefabCatalog prefabCatalog;
        private bool dragging, paused, showPanel = true;
        private bool interactionCollidersReady;
        private bool cameraInitialized;
        private Vector3 cameraPivot;
        private float cameraDistance, cameraYaw, cameraPitch;
        private Vector2 previousPointer;
        private float simulationSpeed = 1f, dragDepth, height;
        private Vector3 dragOffset;
        private Vector2 scrollPos;
        private Vector2 panelPosition = new Vector2(12f, 12f);
        private bool draggingPanel;
        private Vector2 panelDragOffset;
        [Header("Runtime menu layout")]
        [SerializeField, Range(260f, 640f)] private float panelWidth = 340f;
        private const float MinPanelWidth = 260f;
        private const float MaxPanelWidth = 640f;
        private const float PanelHeaderHeight = 42f;
        private GUIStyle panelStyle, cardStyle, titleStyle, sectionStyle, labelStyle, mutedStyle;
        private GUIStyle buttonStyle, activeButtonStyle, sliderStyle, sliderThumbStyle, scrollbarStyle, scrollbarThumbStyle;
        private Texture2D panelBackgroundTex;
        private readonly List<Texture2D> guiTextures = new();
        private float fps, fpsTimer, frameMs = float.NaN, gpuMs = float.NaN;
        private int frames;
        private double lastCpuSeconds;
        private long lastCpuTicks;
        private float cpuPercent = float.NaN;
        private float timingTimer;
        private readonly FrameTiming[] frameTimings = new FrameTiming[1];
        private float sceneCountersTimer = 1f;
        private int sceneParticleCount, sceneColliderCount;
        // Разрешение пересечений — дорогая операция (полный скан сцены). Оно
        // выполняется сразу после собственных изменений Transform (overlapsDirty)
        // и, как страховка от правок вне контроллера, периодически с частотой 2 Гц.
        private bool overlapsDirty = true;
        private const float OverlapScanInterval = 0.5f;
        private float overlapScanTimer;
        // Reuse these collections during periodic overlap scans to avoid GC spikes.
        private readonly List<Transform> overlapRoots = new();
        private readonly HashSet<Transform> overlapSeen = new();
        private Camera cachedCamera;
        private static readonly List<Collider> FirstOverlapColliders = new();
        private static readonly List<Collider> SecondOverlapColliders = new();

        // Модель может состоять из нескольких объектов: например, у критического
        // объекта излучатель лежит дочерним узлом. Выбор хранит всю группу
        // компонентов модели, чтобы клик по родителю открывал меню дочернего
        // излучателя, а клик по дочернему узлу — функции родителя.
        private Transform selectionRoot;
        private readonly List<Component> selectionGroup = new();
        private readonly List<string> selectionTabLabels = new();
        private readonly List<RadiationParticleInfo> particleSnapshot = new(12);
        private readonly List<InspectField> fields = new(32);
        private readonly List<IRadiationEmitterControl> sourceScratch = new();
        private int focusedComponentIndex;
        private int burstAmount = 10;
        private bool showParticleList;
        // Переключение карточек меняет структуру IMGUI. Применяем его только на
        // следующем проходе OnGUI, иначе Layout и Repaint расходятся и Unity
        // пишет "GUILayout mismatch". Компонент запоминаем ссылкой: порядок в
        // selectionGroup после сортировки не совпадает с порядком кликов.
        private Component pendingFocusComponent;
        private const int PendingStateNone = -1, PendingStateHide = 0, PendingStateShow = 1;
        private int pendingParticleListState = PendingStateNone;

        public Component SelectedObject => selectedObject;

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }
            instance = this;
            if (prefabCatalog == null)
                prefabCatalog = Resources.Load<RadiationPrefabCatalog>(RadiationPrefabCatalog.ResourcePath);
            ReportCatalogProblems();
            DontDestroyOnLoad(gameObject);
            SceneManager.sceneLoaded += OnSceneLoaded;
            lastCpuTicks = Process.GetCurrentProcess().TotalProcessorTime.Ticks;
            lastCpuSeconds = Time.realtimeSinceStartupAsDouble;
        }

        private void OnDestroy()
        {
            if (instance == this)
            {
                instance = null;
                SelectionHighlight.ReleaseMaterial();
            }
            SceneManager.sceneLoaded -= OnSceneLoaded;
            ClearMarker();
            ClearGuiTextures();
        }

        private void OnDisable()
        {
            ClearSelection();
            if (!paused) return;
            paused = false;
            Time.timeScale = simulationSpeed;
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            selectedObject = null;
            selectionRoot = null;
            selectionGroup.Clear();
            selectionTabLabels.Clear();
            focusedComponentIndex = 0;
            showParticleList = false;
            ClearPendingInspectorState();
            ClearMarker();
            dragging = false;
            paused = false;
            interactionCollidersReady = false;
            cameraInitialized = false;
            cachedCamera = null;
            Time.timeScale = simulationSpeed;
            globalInspector = null;
            sceneCountersTimer = 1f;
            overlapsDirty = true;
            overlapScanTimer = 0f;
        }



        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (FrameTimingManager.IsFeatureEnabled()) FrameTimingManager.CaptureFrameTimings();
            fpsTimer += dt; frames++;
            if (fpsTimer >= 0.25f)
            {
                fps = frames / fpsTimer;
                frames = 0;
                fpsTimer = 0f;
            }
            timingTimer += dt;
            if (timingTimer >= 0.5f)
            {
                UpdateTimings();
                timingTimer = 0f;
            }
            sceneCountersTimer += dt;
            if (sceneCountersTimer >= .5f)
            {
                sceneParticleCount = (telemetry ??= RadiationParticleSimulation.Telemetry).ActiveParticleCount;
                // Collider counts are diagnostic-only; avoid a full-scene search in
                // the UI update path. The simulation already tracks active emitters.
                sceneColliderCount = 0;
                sceneCountersTimer = 0f;
            }
            if (KeyTogglePanel()) showPanel = !showPanel;
            if (placementKind != PlacementKind.None && PlacementCancelPressed()) CancelPlacement();
            HandlePanelDragging();
            EnsureInteractionColliders();
            HandleSelectionAndDragging();
            // Не оставляем модели пересекающимися после прямой правки Transform,
            // поворота, изменения масштаба или появления в сцене. Полный скан сцены
            // запускается сразу после собственного изменения (overlapsDirty) либо
            // периодически (страховка от правок в инспекторе во время Play Mode).
            overlapScanTimer += dt;
            if (overlapsDirty || overlapScanTimer >= OverlapScanInterval)
            {
                ResolveAllObjectOverlaps();
                overlapsDirty = false;
                overlapScanTimer = 0f;
            }
        }

        /// <summary>Пересекается ли выбранная модель с другой моделью сцены.</summary>
        public static bool HasExternalOverlap(Transform movingRoot)
        {
            if (movingRoot == null || ModelOverlapGuard.IsDosimeterFieldSensor(movingRoot)) return false;
            Physics.SyncTransforms();
            foreach (var component in FindObjectsByType<MonoBehaviour>())
            {
                if (component is not IInspectable inspectable || !inspectable.CanBeSelected) continue;
                if (ModelOverlapGuard.IsDosimeterFieldSensor(component.transform)) continue;
                Transform otherRoot = GetMovementTransform(component);
                if (otherRoot == null || otherRoot == movingRoot || otherRoot.IsChildOf(movingRoot) || movingRoot.IsChildOf(otherRoot)) continue;
                if (TryGetModelSeparation(movingRoot, otherRoot, out _, out _)) return true;
            }
            return false;
        }

        private static bool TryGetModelSeparation(Transform moving, Transform other, out Vector3 direction, out float distance)
        {
            direction = Vector3.zero;
            distance = 0f;
            // The list overload avoids allocating arrays for every pair of models.
            moving.GetComponentsInChildren(true, FirstOverlapColliders);
            other.GetComponentsInChildren(true, SecondOverlapColliders);
            foreach (Collider first in FirstOverlapColliders)
            {
                if (first == null || !first.enabled || !first.gameObject.activeInHierarchy || first.isTrigger) continue;
                foreach (Collider second in SecondOverlapColliders)
                {
                    if (second == null || !second.enabled || !second.gameObject.activeInHierarchy || second.isTrigger) continue;
                    // Reject distant pairs before the more expensive narrow-phase query.
                    if (!first.bounds.Intersects(second.bounds)) continue;
                    if (!TryGetSeparation(first, second, out Vector3 axis, out float depth) || depth <= 0.0001f) continue;
                    if (depth <= distance) continue;
                    direction = axis;
                    distance = depth;
                }
            }
            return distance > 0.0001f;
        }

        private static bool TryGetSeparation(Collider first, Collider second, out Vector3 direction, out float distance)
        {
            // ComputePenetration не поддерживает невыпуклый MeshCollider. Для него
            // пользуемся Bounds; это также улавливает полное вложение коллайдера.
            bool convex = (first is not MeshCollider aMesh || aMesh.convex) &&
                          (second is not MeshCollider bMesh || bMesh.convex);
            if (convex && Physics.ComputePenetration(first, first.transform.position, first.transform.rotation,
                    second, second.transform.position, second.transform.rotation, out direction, out distance))
                return true;
            if (convex)
            {
                direction = Vector3.zero;
                distance = 0f;
                return false;
            }
            Bounds a = first.bounds;
            Bounds b = second.bounds;
            if (!a.Intersects(b))
            {
                direction = Vector3.zero;
                distance = 0f;
                return false;
            }
            float x = Mathf.Min(a.max.x - b.min.x, b.max.x - a.min.x);
            float y = Mathf.Min(a.max.y - b.min.y, b.max.y - a.min.y);
            float z = Mathf.Min(a.max.z - b.min.z, b.max.z - a.min.z);
            if (x <= 0f || y <= 0f || z <= 0f)
            {
                direction = Vector3.zero;
                distance = 0f;
                return false;
            }
            if (x <= y && x <= z) { direction = a.center.x < b.center.x ? Vector3.left : Vector3.right; distance = x; }
            else if (y <= z) { direction = a.center.y < b.center.y ? Vector3.down : Vector3.up; distance = y; }
            else { direction = a.center.z < b.center.z ? Vector3.back : Vector3.forward; distance = z; }
            return true;
        }

        private void ResolveAllObjectOverlaps()
        {
            overlapRoots.Clear();
            overlapSeen.Clear();
            foreach (var component in FindObjectsByType<MonoBehaviour>())
            {
                if (component is not IInspectable inspectable || !inspectable.CanBeSelected) continue;
                if (ModelOverlapGuard.IsDosimeterFieldSensor(component.transform)) continue;
                Transform root = GetMovementTransform(component);
                if (root != null && overlapSeen.Add(root)) overlapRoots.Add(root);
            }
            for (int pass = 0; pass < 3; pass++)
            {
                bool changed = false;
                for (int i = 0; i < overlapRoots.Count; i++)
                {
                    Transform moving = overlapRoots[i];
                    if (moving == null) continue;
                    for (int j = 0; j < overlapRoots.Count; j++)
                    {
                        Transform other = overlapRoots[j];
                        if (i == j || other == null || other.IsChildOf(moving) || moving.IsChildOf(other)) continue;
                        if (!TryGetModelSeparation(moving, other, out Vector3 direction, out float distance)) continue;
                        moving.position += direction * (distance + 0.001f);
                        Physics.SyncTransforms();
                        changed = true;
                    }
                }
                if (!changed) break;
            }
        }

        private void EnsureInteractionColliders()
        {
            if (interactionCollidersReady) return;
            var selectable = FindObjectsByType<MonoBehaviour>();
            foreach (var component in selectable)
            {
                if (component is IGlobalInspectable global) globalInspector ??= global;
                if (component is not IInspectable inspectable || !inspectable.CanBeSelected) continue;
                if (component.GetComponentInChildren<Collider>(true) == null)
                {
                    var marker = new GameObject("Interaction Handle");
                    marker.AddComponent<RadiationInteractionHandle>();
                    marker.AddComponent<BoxCollider>().isTrigger = true;
                    marker.transform.SetParent(component.transform, false);
                    // Держим постоянный МИРОВОЙ размер .35, иначе при большом масштабе
                    // родителя невидимый коллайдер разрастается и перехватывает клики
                    // по всей сцене.
                    Vector3 lossy = component.transform.lossyScale;
                    marker.transform.localScale = new Vector3(
                        .35f / Mathf.Max(.0001f, Mathf.Abs(lossy.x)),
                        .35f / Mathf.Max(.0001f, Mathf.Abs(lossy.y)),
                        .35f / Mathf.Max(.0001f, Mathf.Abs(lossy.z)));
                }
            }
            interactionCollidersReady = true;
        }

        private void UpdateTimings()
        {
            frameMs = fps > 0.01f ? 1000f / fps : float.NaN;
            try
            {
                if (FrameTimingManager.GetLatestTimings(1, frameTimings) > 0)
                    gpuMs = frameTimings[0].gpuFrameTime > 0 ? (float)frameTimings[0].gpuFrameTime : float.NaN;
                else gpuMs = float.NaN;
            }
            catch { gpuMs = float.NaN; }
            try
            {
                using Process p = Process.GetCurrentProcess();
                long nowTicks = p.TotalProcessorTime.Ticks;
                double now = Time.realtimeSinceStartupAsDouble;
                double wall = now - lastCpuSeconds;
                cpuPercent = wall > 0 ? (float)((nowTicks - lastCpuTicks) / (double)TimeSpan.TicksPerSecond / wall / Math.Max(1, Environment.ProcessorCount) * 100.0) : float.NaN;
                lastCpuTicks = nowTicks; lastCpuSeconds = now;
            }
            catch { cpuPercent = float.NaN; }
        }

        private void HandleCameraNavigation()
        {
            Camera cam = GetActiveCamera();
            if (cam == null) return;
            if (PointerOverPanel())
            {
                previousPointer = PointerPosition();
                return;
            }
            if (!cameraInitialized)
            {
                cameraPivot = cam.transform.position + cam.transform.forward * 8f;
                cameraDistance = Mathf.Max(1f, Vector3.Distance(cam.transform.position, cameraPivot));
                Vector3 angles = cam.transform.eulerAngles; cameraYaw = angles.y; cameraPitch = angles.x;
                cameraInitialized = true;
            }
            Vector2 pointer = PointerPosition();
            Vector2 delta = pointer - previousPointer;
            previousPointer = pointer;
            bool middle = MiddleHeld();
            if (middle)
            {
                bool shift = ShiftHeld();
                if (shift)
                {
                    Vector3 right = cam.transform.right, up = cam.transform.up;
                    float pan = cameraDistance * 0.0025f;
                    cameraPivot -= (right * delta.x + up * delta.y) * pan;
                }
                else
                {
                    cameraYaw += delta.x * 0.35f;
                    cameraPitch = Mathf.Clamp(cameraPitch - delta.y * 0.35f, -89f, 89f);
                }
            }
            float wheel = MouseWheel();
            if (Mathf.Abs(wheel) > 0.001f) cameraDistance = Mathf.Clamp(cameraDistance * Mathf.Pow(0.8f, wheel), 0.5f, 200f);
            Quaternion rotation = Quaternion.Euler(cameraPitch, cameraYaw, 0f);
            cam.transform.SetPositionAndRotation(cameraPivot - rotation * Vector3.forward * cameraDistance, rotation);
        }

        private static bool MiddleHeld()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null && Mouse.current.middleButton.isPressed;
#else
            return Input.GetMouseButton(2);
#endif
        }
        private static bool ShiftHeld()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && (Keyboard.current.leftShiftKey.isPressed || Keyboard.current.rightShiftKey.isPressed);
#else
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
#endif
        }
        private static float MouseWheel()
        {
#if ENABLE_INPUT_SYSTEM
            if (Mouse.current == null) return 0f;
            // Input System versions/devices may report either wheel ticks (1) or
            // legacy-style units (120). Normalize both to a single tick value.
            float value = Mouse.current.scroll.ReadValue().y;
            return Mathf.Abs(value) > 10f ? value / 120f : value;
#else
            return Input.mouseScrollDelta.y;
#endif
        }

        private void HandleSelectionAndDragging()
        {
            // Отпускание мыши всегда завершает перетаскивание, даже если курсор
            // оказался над панелью UI. Раньше ранний выход по панели оставлял
            // dragging == true и объект продолжал ехать за курсором.
            if (!PointerHeld() || !Application.isFocused)
            {
                dragging = false;
                return;
            }
            if (MiddleHeld())
            {
                dragging = false;
                return;
            }
            // IMGUI does not create an EventSystem pointer event. Use the actual panel rectangle,
            // otherwise a click on the panel can steal the drag state or block world selection.
            if (PointerOverPanel()) return;
            if (PointerDown())
            {
                Camera cam = GetActiveCamera();
                if (placementKind != PlacementKind.None)
                {
                    if (cam == null)
                    {
                        placementStatus = "Нет активной камеры — размещение невозможно.";
                        return;
                    }
                    TryPlaceAt(cam, PointerPosition(), out _, out placementStatus);
                    return;
                }
                if (cam == null) return;
                Ray ray = cam.ScreenPointToRay(PointerPosition());
                Component candidate = PickSelectable(ray);
                if (candidate == null)
                {
                    // Клик по пустому месту снимает выбор.
                    ClearSelection();
                    return;
                }
                Select(candidate);
                Transform movementTransform = GetMovementTransform(candidate);
                Plane plane = new Plane(Vector3.up, movementTransform.position);
                if (plane.Raycast(ray, out dragDepth))
                {
                    dragOffset = movementTransform.position - ray.GetPoint(dragDepth);
                    height = movementTransform.position.y;
                    dragging = true;
                }
                return;
            }
            if (!dragging || selectedObject == null) return;
            Camera activeCamera = GetActiveCamera();
            if (activeCamera == null) return;
            Ray dragRay = activeCamera.ScreenPointToRay(PointerPosition());
            Plane dragPlane = new Plane(Vector3.up, new Vector3(0f, height, 0f));
            if (dragPlane.Raycast(dragRay, out float distance))
            {
                Vector3 p = dragRay.GetPoint(distance) + new Vector3(dragOffset.x, 0f, dragOffset.z);
                Transform movementTransform = GetMovementTransform(selectedObject);
                if (movementTransform == null) return;
                Vector3 previousPosition = movementTransform.position;
                movementTransform.position = new Vector3(p.x, height, p.z);
                Physics.SyncTransforms();
                // Проверяем уже установленную позицию. Если объект полностью
                // оказался внутри другого объекта, ComputePenetration может не
                // вернуть результат для невыпуклого MeshCollider, поэтому
                // HasExternalOverlap дополнительно сравнивает Bounds.
                if (HasExternalOverlap(movementTransform))
                {
                    movementTransform.position = previousPosition;
                    Physics.SyncTransforms();
                }
            }
        }

        /// <summary>
        /// Размещает выбранную в меню модель в точке экрана. Единственный путь
        /// создания объектов: его используют и клик по сцене, и тесты.
        /// Возвращает false, если объект не создан; причина попадает в message,
        /// а режим размещения остаётся активным, чтобы можно было кликнуть ещё раз.
        /// </summary>
        public bool TryPlaceAt(Camera camera, Vector2 screenPosition, out GameObject placed, out string message)
        {
            placed = null;
            message = null;
            PlacementKind kind = placementKind;
            if (kind == PlacementKind.None)
            {
                message = "Сначала выберите объект в меню «ДОБАВИТЬ ОБЪЕКТ».";
                return false;
            }
            if (camera == null)
            {
                message = "Нет активной камеры — размещение невозможно.";
                return false;
            }
            if (!TryResolvePrefab(kind, out GameObject prefab))
            {
                message = CatalogProblemMessage(kind);
                return false;
            }
            if (!TryFindPlacementPoint(camera, screenPosition, out Vector3 surfacePoint))
            {
                message = "Кликните по полу или другой поверхности, чтобы разместить объект.";
                return false;
            }

            GameObject instance;
            try
            {
                instance = Instantiate(prefab, surfacePoint, prefab.transform.rotation);
            }
            catch (Exception exception)
            {
                // Битая ссылка каталога кидает MissingReferenceException при
                // обращении к transform. Логируем причину и не роняем Update.
                Debug.LogError($"Не удалось создать «{LabelOf(kind)}» из каталога префабов: {exception.Message}", this);
                message = CatalogProblemMessage(kind);
                return false;
            }
            if (instance == null)
            {
                message = CatalogProblemMessage(kind);
                return false;
            }

            if (kind == PlacementKind.Source && instance.GetComponentInChildren<RadiationSource>() == null)
            {
                Destroy(instance);
                message = $"В модели «{LabelOf(kind)}» нет компонента RadiationSource.";
                return false;
            }

            // Ставим модель на поверхность: Instantiate даёт центр префаба,
            // из-за чего половина объекта уходила под пол.
            Physics.SyncTransforms();
            instance.transform.position = RestOnSurface(instance, surfacePoint);
            Physics.SyncTransforms();
            if (HasExternalOverlap(instance.transform))
            {
                Destroy(instance);
                message = "Место занято другим объектом — кликните по свободному месту.";
                return false;
            }

            interactionCollidersReady = false;
            placementKind = PlacementKind.None;
            placed = instance;
            overlapsDirty = true;
            Select(FindInspectableComponent(instance));
            message = $"Размещено: {LabelOf(kind)}.";
            return true;
        }

        private bool TryResolvePrefab(PlacementKind kind, out GameObject prefab)
        {
            prefab = null;
            if (prefabCatalog == null)
                prefabCatalog = Resources.Load<RadiationPrefabCatalog>(RadiationPrefabCatalog.ResourcePath);
            if (prefabCatalog == null)
            {
                ReportCatalogProblems();
                return false;
            }
            return prefabCatalog.TryGet(kind, out prefab);
        }

        private string CatalogProblemMessage(PlacementKind kind)
        {
            ReportCatalogProblems();
            return catalogProblem != null
                ? catalogProblem + " Запустите Tools → Radiation → Repair Prefab Catalog."
                : $"Модель «{LabelOf(kind)}» не назначена в каталоге префабов.";
        }

        /// <summary>
        /// Каталог префабов — единственный источник моделей меню размещения.
        /// Раньше битая ссылка в нём приводила только к молчаливому отказу или
        /// исключению при клике, поэтому о проблеме сообщаем сразу при старте.
        /// </summary>
        private void ReportCatalogProblems()
        {
            if (prefabCatalog == null)
            {
                catalogProblem = "Каталог префабов не найден: Assets/Resources/RadiationPrefabCatalog.asset.";
                Debug.LogError(catalogProblem, this);
                return;
            }
            string missing = prefabCatalog.DescribeMissing();
            if (missing == null)
            {
                catalogProblem = null;
                return;
            }
            catalogProblem = "В каталоге префабов нет модели для: " + missing + ".";
            Debug.LogError(catalogProblem + " Откройте Tools → Radiation → Repair Prefab Catalog.", this);
        }

        /// <summary>
        /// Точка поверхности под курсором. Датчики поля дозиметров пропускаются:
        /// иначе клик по полу внутри поля ставил объект на верх шара.
        /// </summary>
        private static bool TryFindPlacementPoint(Camera camera, Vector2 screenPosition, out Vector3 point)
        {
            point = Vector3.zero;
            Ray ray = camera.ScreenPointToRay(screenPosition);
            RaycastHit[] hits = Physics.RaycastAll(ray, 1000f, ~0, QueryTriggerInteraction.Ignore);
            if (hits != null && hits.Length > 0)
            {
                Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
                foreach (RaycastHit hit in hits)
                {
                    if (hit.collider == null) continue;
                    if (ModelOverlapGuard.IsDosimeterFieldSensor(hit.collider.transform)) continue;
                    point = hit.point;
                    return true;
                }
            }
            // В части сценариев пола нет вовсе. Проекция клика на плоскость XZ
            // сохраняет работоспособность размещения вместо молчаливого отказа.
            Plane placementPlane = new Plane(Vector3.up, Vector3.zero);
            if (!placementPlane.Raycast(ray, out float distance)) return false;
            point = ray.GetPoint(distance);
            return true;
        }

        private static Vector3 RestOnSurface(GameObject instance, Vector3 surfacePoint)
        {
            float bottom = LowestPoint(instance);
            if (float.IsNaN(bottom)) return surfacePoint;
            return surfacePoint + Vector3.up * (surfacePoint.y - bottom);
        }

        private static float LowestPoint(GameObject root)
        {
            float bottom = float.PositiveInfinity;
            foreach (Collider collider in root.GetComponentsInChildren<Collider>(true))
                if (collider != null && collider.enabled && !collider.isTrigger)
                    bottom = Mathf.Min(bottom, collider.bounds.min.y);
            if (!float.IsPositiveInfinity(bottom)) return bottom;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
                if (renderer != null) bottom = Mathf.Min(bottom, renderer.bounds.min.y);
            return float.IsPositiveInfinity(bottom) ? float.NaN : bottom;
        }

        private static Component FindInspectableComponent(GameObject instance)
        {
            if (instance == null) return null;
            foreach (var behaviour in instance.GetComponents<MonoBehaviour>())
                if (behaviour is IInspectable inspector && inspector.CanBeSelected) return behaviour;
            foreach (var behaviour in instance.GetComponentsInChildren<MonoBehaviour>(true))
                if (behaviour is IInspectable inspector && inspector.CanBeSelected) return behaviour;
            return instance.GetComponent<MonoBehaviour>();
        }

        private static Component PickSelectable(Ray ray)
        {
            RaycastHit[] hits = Physics.RaycastAll(ray, 1000f, ~0, QueryTriggerInteraction.Collide);
            if (hits == null || hits.Length == 0) return null;
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            for (int i = 0; i < hits.Length; i++)
            {
                if (hits[i].collider == null) continue;
                // Модель излучателя состоит из мешей, а сам RadiationSource лежит
                // рядом с ними внутри той же модели. Поэтому ищем источник в корне
                // модели, а не только среди родителей коллайдера: иначе клик по
                // модели выбирал случайный компонент (барьер/зеркало).
                Component source = FindSourceInModel(hits[i].collider.transform);
                if (source != null) return source;
                Component candidate = FindSelectable(hits[i].collider);
                if (candidate != null) return candidate;
            }
            return null;
        }

        private static Component FindSourceInModel(Transform hit)
        {
            for (Transform t = hit; t != null; t = t.parent)
            {
                foreach (var b in t.GetComponents<MonoBehaviour>())
                    if (b is IRadiationEmitterControl) return b;
                if (!IsModelRoot(t)) continue;
                foreach (var b in t.GetComponentsInChildren<MonoBehaviour>(true))
                    if (b is IRadiationEmitterControl) return b;
            }
            return null;
        }

        private static Transform GetMovementTransform(Component candidate)
        {
            if (candidate == null) return null;
            // Дочерний компонент может явно передать корневой объект для перемещения.
            // Это позволяет выбирать RadiationMagnet внутри модели, но двигать всю модель.
            if (candidate is IMovementTargetProvider provider && provider.MovementTarget != null)
                return provider.MovementTarget;
            Transform start = candidate.transform;
            Transform root = start;
            Transform parent = start.parent;
            // Поднимаемся до корня модели излучателя, но не в общий контейнер
            // сцены: если в родителе лежат дозиметры, магниты и т.п., движение
            // ограничивается самим объектом, чтобы не утащить всю сцену.
            while (parent != null && IsModelRoot(parent))
            {
                root = parent;
                parent = parent.parent;
            }
            return root;
        }

        private static bool IsModelRoot(Transform t)
        {
            if (t.GetComponent<Camera>() != null || t.GetComponent<Light>() != null) return false;
            int emitters = 0;
            foreach (var b in t.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (b is not IInspectable inspector) continue;
                if (inspector.SelectionRole == InspectableRole.Emitter) emitters++;
                else if (inspector.SelectionRole == InspectableRole.Standalone && (b.transform != t || b is not IEmitterHost)) return false;
            }
            return emitters <= 1;
        }

        private float PanelWidth => Mathf.Clamp(panelWidth, MinPanelWidth, MaxPanelWidth);
        private float PanelHeight => Mathf.Min(Screen.height, Mathf.Max(120f, Mathf.Min(600f, Screen.height - 24f)));

        private Rect PanelRect => new Rect(panelPosition.x, panelPosition.y, PanelWidth, PanelHeight);

        private Vector2 GuiPointerPosition()
        {
            Vector2 p = PointerPosition();
            return new Vector2(p.x, Screen.height - p.y);
        }

        private void HandlePanelDragging()
        {
            float width = showPanel ? PanelWidth : 120f;
            float height = showPanel ? PanelHeight : 28f;
            panelPosition.x = Mathf.Clamp(panelPosition.x, 0f, Mathf.Max(0f, Screen.width - width));
            panelPosition.y = Mathf.Clamp(panelPosition.y, 0f, Mathf.Max(0f, Screen.height - height));

            if (!PointerHeld() || !Application.isFocused)
            {
                draggingPanel = false;
                return;
            }
            Vector2 pointer = GuiPointerPosition();
            // Перетаскивание начинается только с заголовка, но не с кнопки «Скрыть».
            if (PointerDown() && showPanel &&
                new Rect(panelPosition.x, panelPosition.y, PanelWidth - 92f, PanelHeaderHeight).Contains(pointer))
            {
                panelDragOffset = pointer - panelPosition;
                draggingPanel = true;
            }
            if (draggingPanel)
            {
                panelPosition.x = Mathf.Clamp(pointer.x - panelDragOffset.x, 0f, Mathf.Max(0f, Screen.width - PanelWidth));
                panelPosition.y = Mathf.Clamp(pointer.y - panelDragOffset.y, 0f, Mathf.Max(0f, Screen.height - PanelHeight));
            }
        }

        private bool PointerOverPanel()
        {
            Vector2 pointer = GuiPointerPosition();
            return showPanel ? PanelRect.Contains(pointer) :
                new Rect(panelPosition.x, panelPosition.y, 120f, 28f).Contains(pointer);
        }

        private Camera GetActiveCamera()
        {
            Camera cam = Camera.main;
            if (cam != null && cam.isActiveAndEnabled) return cachedCamera = cam;
            if (cachedCamera != null && cachedCamera.isActiveAndEnabled) return cachedCamera;
            foreach (var candidate in FindObjectsByType<Camera>())
                if (candidate.isActiveAndEnabled) return cachedCamera = candidate;
            return cachedCamera = null;
        }

        private static Component FindSelectable(Collider collider)
        {
            for (Transform node = collider.transform; node != null; node = node.parent)
                foreach (var b in node.GetComponents<MonoBehaviour>())
                    if (b is IInspectable inspector && inspector.CanBeSelected) return b;
            return null;
        }

        private static bool IsPointerOverUi()
        {
            if (EventSystem.current == null) return false;
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null && EventSystem.current.IsPointerOverGameObject(Mouse.current.deviceId);
#else
            return EventSystem.current.IsPointerOverGameObject();
#endif
        }
        private static Vector2 PointerPosition()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
#else
            return Input.mousePosition;
#endif
        }
        private static bool KeyTogglePanel()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.f1Key.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.F1);
#endif
        }

        private static bool PlacementCancelPressed()
        {
#if ENABLE_INPUT_SYSTEM
            bool escape = Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
            bool rightClick = Mouse.current != null && Mouse.current.rightButton.wasPressedThisFrame;
            return escape || rightClick;
#else
            return Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1);
#endif
        }

        private static bool PointerDown()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame;
#else
            return Input.GetMouseButtonDown(0);
#endif
        }
        private static bool PointerHeld()
        {
#if ENABLE_INPUT_SYSTEM
            return Mouse.current != null && Mouse.current.leftButton.isPressed;
#else
            return Input.GetMouseButton(0);
#endif
        }

        private void Select(Component component)
        {
            if (component == null)
            {
                ClearSelection();
                return;
            }
            if (selectedObject == component) return;
            selectedObject = component;
            Transform movementTransform = GetMovementTransform(component);
            if (movementTransform == null)
            {
                ClearSelection();
                return;
            }
            height = movementTransform.position.y;
            BuildSelectionGroup(component);
            RefreshSelectionMarker();
        }

        /// <summary>
        /// Собирает все компоненты модели: сам узел, его родительскую модель и
        /// вложенные узлы. Благодаря этому один клик даёт доступ и к функциям
        /// родителя (например CriticalRadiationObject), и к меню частиц
        /// дочернего излучателя.
        /// </summary>
        private void BuildSelectionGroup(Component clicked)
        {
            selectionGroup.Clear();
            selectionTabLabels.Clear();
            focusedComponentIndex = 0;
            showParticleList = false;
            ClearPendingInspectorState();
            selectionRoot = clicked != null ? GetMovementTransform(clicked) : null;
            if (selectionRoot == null)
            {
                return;
            }

            foreach (var b in selectionRoot.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (b is not IInspectable inspector) continue;
                if (selectionRoot.GetComponent<IGlobalInspectable>() != null && b != clicked && inspector is not IGlobalInspectable) continue;
                selectionGroup.Add(b);
            }
            selectionGroup.Sort(CompareInspectionPriority);
            focusedComponentIndex = Mathf.Max(0, selectionGroup.IndexOf(clicked));
            foreach (var b in selectionGroup) selectionTabLabels.Add(DescribeComponent(b));
        }

        private static int CompareInspectionPriority(Component left, Component right)
        {
            int byDepth = DepthOf(left).CompareTo(DepthOf(right));
            if (byDepth != 0) return byDepth;
            return InspectionPriority(left).CompareTo(InspectionPriority(right));
        }

        private static int DepthOf(Component component)
        {
            int depth = 0;
            for (Transform t = component != null ? component.transform : null; t != null; t = t.parent) depth++;
            return depth;
        }

        private static int InspectionPriority(Component c) => (c as IInspectable)?.InspectorOrder ?? int.MaxValue;
        private static string DescribeComponent(Component c) => (c as IInspectable)?.InspectorTitle ?? "Компонент";

        private Component FocusedComponent =>
            focusedComponentIndex >= 0 && focusedComponentIndex < selectionGroup.Count
                ? selectionGroup[focusedComponentIndex]
                : selectedObject;

        private void ClearSelection()
        {
            if (selectedObject == null) return;
            selectedObject = null;
            selectionRoot = null;
            selectionGroup.Clear();
            selectionTabLabels.Clear();
            focusedComponentIndex = 0;
            showParticleList = false;
            dragging = false;
            ClearPendingInspectorState();
            ClearMarker();
        }

        private void ClearMarker()
        {
            if (outlinedSelection is Component c && c != null) outlinedSelection.OnSelectionChanged(false);
            outlinedSelection = null;
            if (selectionMarker != null)
            {
                Destroy(selectionMarker);
            }

            selectionMarker = null;
        }
        private void RefreshSelectionMarker()
        {
            if (selectedObject == null) return;
            Transform target = GetMovementTransform(selectedObject);
            ClearMarker();
            if (target == null) return;
            outlinedSelection = selectedObject as ISelectionAware;
            outlinedSelection?.OnSelectionChanged(true);
            selectionMarker = SelectionHighlight.Create(target.gameObject, SelectionColor);
        }

        /// <summary>
        /// Отложенная смена структуры инспектора. Кнопки GUILayout не могут
        /// менять состав карточек внутри того же прохода OnGUI: Layout и Repaint
        /// разойдутся и Unity напишет "GUILayout mismatch". Поэтому запрос
        /// копится, а применяется в начале следующего прохода.
        /// </summary>
        private void QueueFocusedComponent(Component component)
        {
            if (component == null) return;
            pendingFocusComponent = component;
        }

        private void QueueParticleList(bool visible) =>
            pendingParticleListState = visible ? PendingStateShow : PendingStateHide;

        private void ClearPendingInspectorState()
        {
            pendingFocusComponent = null;
            pendingParticleListState = PendingStateNone;
        }

        private void ApplyPendingInspectorState()
        {
            Component target = pendingFocusComponent;
            pendingFocusComponent = null;
            if (target != null)
            {
                // Ищем перебором: обычный IndexOf использует Equals, а у уничтоженных
                // UnityEngine.Object нужна перегрузка оператора ==.
                for (int i = 0; i < selectionGroup.Count; i++)
                {
                    if (selectionGroup[i] != target) continue;
                    focusedComponentIndex = i;
                    break;
                }
            }

            switch (pendingParticleListState)
            {
                case PendingStateShow: showParticleList = true; break;
                case PendingStateHide: showParticleList = false; break;
            }
            pendingParticleListState = PendingStateNone;
        }

        private void OnGUI()
        {
            ApplyPendingInspectorState();
            EnsureStyles();
            GUI.color = Color.white;
            GUI.backgroundColor = Color.white;
            GUI.contentColor = Color.white;

            if (!showPanel)
            {
                if (GUI.Button(new Rect(panelPosition.x, panelPosition.y, 120, 28), "Показать UI", buttonStyle)) showPanel = true;
                return;
            }

            GUILayout.BeginArea(PanelRect, panelStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label("RADIATION SANDBOX", titleStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Скрыть", buttonStyle, GUILayout.Width(72f))) showPanel = false;
            GUILayout.EndHorizontal();
            GUILayout.Label("Сцена: " + SceneManager.GetActiveScene().name, mutedStyle);
            GUILayout.Space(4);
            float newPanelWidth = DrawSlider($"Ширина меню: {PanelWidth:0} px", PanelWidth, MinPanelWidth, MaxPanelWidth,
                "Изменяет ширину панели меню.");
            if (!Mathf.Approximately(newPanelWidth, panelWidth))
            {
                panelWidth = Mathf.Clamp(newPanelWidth, MinPanelWidth, MaxPanelWidth);
                panelPosition.x = Mathf.Clamp(panelPosition.x, 0f, Mathf.Max(0f, Screen.width - PanelWidth));
            }
            GUILayout.Space(4);

            GUIStyle prevThumb = GUI.skin.verticalScrollbarThumb;
            GUI.skin.verticalScrollbarThumb = scrollbarThumbStyle;
            scrollPos = GUILayout.BeginScrollView(scrollPos, false, false, GUIStyle.none, scrollbarStyle);

            GUILayout.BeginVertical(cardStyle);
            GUILayout.Label($"FPS {fps:0}  |  Frame {FormatMs(frameMs)}  |  GPU {FormatMs(gpuMs)}", labelStyle);
            GUILayout.Label($"CPU {FormatPercent(cpuPercent)}  |  Частицы {sceneParticleCount}  |  Коллайдеры {sceneColliderCount}", mutedStyle);
            GUILayout.EndVertical();

            GUILayout.BeginVertical(cardStyle);
            GUILayout.Label("СИМУЛЯЦИЯ", sectionStyle);
            bool newPaused = GUILayout.Toggle(paused, paused ? "▶  Продолжить" : "Ⅱ  Пауза", buttonStyle);
            if (newPaused != paused)
            {
                paused = newPaused;
                Time.timeScale = paused ? 0f : simulationSpeed;
            }
            GUILayout.Space(4);
            float speed = DrawSlider($"Скорость: {simulationSpeed:0.00}x", simulationSpeed, 0.1f, 3f,
                "Ускоряет или замедляет течение времени симуляции.");
            if (!Mathf.Approximately(speed, simulationSpeed))
            {
                simulationSpeed = speed;

                if (!paused)
                {
                    Time.timeScale = simulationSpeed;
                }
            }
            GUILayout.Space(4);
            if (GUILayout.Button("Перезагрузить сцену", buttonStyle))
            {
                simulationSpeed = 1f;
                paused = false;
                Time.timeScale = 1f;
                SceneManager.LoadScene(SceneManager.GetActiveScene().name);
            }
            GUILayout.EndVertical();

            GUILayout.Label("Камера: фиксированная", mutedStyle);
            DrawScenarioButtons();
            DrawObjectCreationMenu();
            DrawDosimeterFieldMenu();
            DrawSelectedInspector();

            GUILayout.EndScrollView();
            GUI.skin.verticalScrollbarThumb = prevThumb;
            GUILayout.EndArea();
        }

        private float DrawSlider(string title, float value, float minimum, float maximum, string description)
        {
            GUILayout.Label(title, labelStyle);
            float result = GUILayout.HorizontalSlider(value, minimum, maximum, sliderStyle, sliderThumbStyle);
            if (!string.IsNullOrWhiteSpace(description)) GUILayout.Label(description, mutedStyle);
            return result;
        }

        private void DrawObjectCreationMenu()
        {
            GUILayout.BeginVertical(cardStyle);
            GUILayout.Label("ДОБАВИТЬ ОБЪЕКТ", sectionStyle);
            if (catalogProblem != null)
                GUILayout.Label(catalogProblem + " Tools → Radiation → Repair Prefab Catalog.", mutedStyle);
            GUILayout.Label("Выберите тип и кликните по сцене для размещения.", mutedStyle);
            // Кнопки раскладываются по две в ряд: подписи моделей длиннее одной
            // шестой части панели и в общем ряду обрезались.
            for (int row = 0; row < MenuKinds.Length; row += PlacementButtonsPerRow)
            {
                GUILayout.BeginHorizontal();
                for (int column = 0; column < PlacementButtonsPerRow; column++)
                {
                    int index = row + column;
                    if (index >= MenuKinds.Length) break;
                    PlacementKind kind = MenuKinds[index];
                    if (GUILayout.Button(LabelOf(kind), KindButtonStyle(kind))) BeginPlacement(kind);
                }
                GUILayout.EndHorizontal();
            }
            if (placementKind != PlacementKind.None)
            {
                GUILayout.Label($"Режим размещения: {LabelOf(placementKind)}. Кликните по свободному месту (Esc — отмена).", mutedStyle);
                if (GUILayout.Button("Отмена размещения", buttonStyle)) CancelPlacement();
            }
            if (!string.IsNullOrEmpty(placementStatus)) GUILayout.Label(placementStatus, mutedStyle);
            GUILayout.EndVertical();
        }

        public enum PlacementKind { None, OpaqueBarrier, Lead, Mirror, Magnet, Dosimeter, Source, LeadWall }

        /// <summary>
        /// Виды размещения в порядке кнопок меню «ДОБАВИТЬ ОБЪЕКТ». Массив общий
        /// с каталогом префабов, поэтому описание нехватки моделей всегда
        /// совпадает с составом меню.
        /// </summary>
        public static readonly PlacementKind[] MenuKinds =
        {
            PlacementKind.OpaqueBarrier,
            PlacementKind.LeadWall,
            PlacementKind.Lead,
            PlacementKind.Mirror,
            PlacementKind.Magnet,
            PlacementKind.Dosimeter,
            PlacementKind.Source
        };

        private const int PlacementButtonsPerRow = 2;

        private PlacementKind placementKind;
        private string placementStatus, catalogProblem;

        /// <summary>Подпись вида размещения: одна и та же на кнопке, в подсказке и в статусе.</summary>
        public static string LabelOf(PlacementKind kind) => kind switch
        {
            PlacementKind.OpaqueBarrier => "Бетонная стена",
            PlacementKind.LeadWall => "Свинцовая стена",
            PlacementKind.Lead => "Арматура",
            PlacementKind.Mirror => "Зеркало",
            PlacementKind.Magnet => "Магнит",
            PlacementKind.Dosimeter => "Шар",
            PlacementKind.Source => "Излучатель",
            _ => "Объект"
        };

        private GUIStyle KindButtonStyle(PlacementKind kind) => placementKind == kind ? activeButtonStyle : buttonStyle;

        /// <summary>Вид, выбранный для размещения; <see cref="PlacementKind.None"/> — режим выключен.</summary>
        public PlacementKind ActivePlacementKind => placementKind;

        /// <summary>Включает режим размещения выбранного вида (кнопки меню и тесты).</summary>
        public void BeginPlacement(PlacementKind kind)
        {
            placementKind = kind;
            placementStatus = null;
        }

        public void CancelPlacement()
        {
            placementKind = PlacementKind.None;
            placementStatus = null;
        }

        private void DrawDosimeterFieldMenu()
        {
            if (globalInspector is not Component c || c == null) return;
            GUILayout.BeginVertical(cardStyle);
            GUILayout.Label(globalInspector.GlobalPanelTitle, sectionStyle);
            DrawProperties(globalInspector);
            GUILayout.EndVertical();
        }

        private static string FormatMs(float v) => float.IsNaN(v) ? "N/A" : v.ToString("0.0") + " ms";
        private static string FormatPercent(float v) => float.IsNaN(v) ? "N/A" : v.ToString("0.0") + "%";

        private void DrawScenarioButtons()
        {
            string activeScene = SceneManager.GetActiveScene().name;
            GUILayout.BeginVertical(cardStyle);
            GUILayout.Label("СЦЕНАРИИ", sectionStyle);
            string[] names = { "Сцена 1", "Сцена 2", "Сцена 3" };
            for (int row = 0; row < 2; row++)
            {
                GUILayout.BeginHorizontal();
                for (int col = 0; col < 2; col++)
                {
                    int i = row * 2 + col;
                    if (i >= names.Length) break;
                    GUIStyle style = IsScenarioScene(activeScene, i) ? activeButtonStyle : buttonStyle;
                    if (GUILayout.Button(names[i], style))
                    {
                        LoadScenarioScene(i);
                    }
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical();
        }

        private static bool IsScenarioScene(string sceneName, int index) => index switch
        {
            0 => sceneName == "1",
            1 => sceneName == "2",
            2 => sceneName == "3",
            _ => false
        };

        private static void LoadScenarioScene(int index)
        {
            string[] sceneNames = { "1", "2", "3" };
            if (index < 0 || index >= sceneNames.Length) return;
            SceneManager.LoadScene(sceneNames[index]);
        }

        private void DrawSelectedInspector()
        {
            GUILayout.BeginVertical(cardStyle);
            if (selectedObject == null)
            {
                GUILayout.Label("ИНСПЕКТОР", sectionStyle);
                GUILayout.Label("Кликните по объекту для выбора и перетаскивания.", mutedStyle);
                GUILayout.EndVertical();
                return;
            }

            GUILayout.Label("ВЫБРАНО: " + selectedObject.name, sectionStyle);
            if (selectionGroup.Count > 1)
                GUILayout.Label($"Модель содержит компонентов: {selectionGroup.Count}. Функции родителя и дочерних узлов собраны ниже.", mutedStyle);

            // Инспектор работает с тем же Transform, что и перетаскивание,
            // иначе высота/поворот/размер менялись у дочернего компонента,
            // а мышью двигалась вся модель.
            Transform target = GetMovementTransform(selectedObject);
            if (target == null)
            {
                GUILayout.EndVertical();
                return;
            }

            DrawTransformControls(target);
            DrawComponentTabs();

            GUILayout.Space(4);
            Component focused = FocusedComponent;
            for (int i = 0; i < selectionGroup.Count; i++)
            {
                Component component = selectionGroup[i];
                if (component == null) continue;
                if (component == focused) DrawInspectionBlock(component, true);
                else DrawInspectionBlock(component, false);
            }

            DrawModelParticleMenu();
            GUILayout.EndVertical();
        }

        private void DrawModelParticleMenu()
        {
            sourceScratch.Clear();
            foreach (Component c in selectionGroup)
                if (c != null && c is IRadiationEmitterControl source) sourceScratch.Add(source);
            if (sourceScratch.Count == 0) return;
            GUILayout.BeginVertical(cardStyle);
            GUILayout.Label("МЕНЮ ЧАСТИЦ", sectionStyle);
            burstAmount = Mathf.RoundToInt(DrawSlider($"Залп: {burstAmount}", burstAmount, 1f, 5000f, "Частиц на каждый активный излучатель."));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Залп", buttonStyle)) foreach (var source in sourceScratch) source.EmitBurst(burstAmount);
            if (GUILayout.Button("Очистить", buttonStyle)) foreach (var source in sourceScratch) source.ClearParticles();
            if (GUILayout.Button(showParticleList ? "Скрыть список" : "Список", buttonStyle)) QueueParticleList(!showParticleList);
            GUILayout.EndHorizontal();
            int total = 0;
            foreach (var source in sourceScratch)
            {
                total += source.ActiveParticleCount;
                GUILayout.BeginHorizontal();
                GUILayout.Label($"{source.EmitterName}: {source.ActiveParticleCount}/{source.MaxParticles}", mutedStyle);
                if (GUILayout.Button(source.EmissionEnabled ? "Стоп" : "Пуск", buttonStyle, GUILayout.Width(64f)))
                    source.EmissionEnabled = !source.EmissionEnabled;
                GUILayout.EndHorizontal();
            }
            if (showParticleList)
            {
                particleSnapshot.Clear();
                foreach (var source in sourceScratch) source.CopyParticleInfo(particleSnapshot, 12);
                foreach (var p in particleSnapshot)
                    GUILayout.Label($"{p.Type} · I {p.Intensity:0.000} · t {p.RemainingLifetime:0.0}с · s {p.TraveledDistance:0.0} · v {p.Speed:0.0}", mutedStyle);
                if (total > particleSnapshot.Count) GUILayout.Label($"… и ещё {total - particleSnapshot.Count}", mutedStyle);
            }
            GUILayout.EndVertical();
        }

        private void DrawTransformControls(Transform target)
        {
            float newHeight = DrawSlider($"Высота: {height:0.00}", height, -10f, 10f,
                "Перемещает выбранную модель вверх или вниз по мировой оси Y.");
            // Применяем только при реальном изменении: раньше позиция и поворот
            // перезаписывались каждый кадр, и при выборе дочернего объекта внутри
            // модели с малым масштабом модель уезжала из вида.
            if (!Mathf.Approximately(newHeight, height))
            {
                // Высота — тоже перемещение, поэтому модель не должна уйти внутрь
                // другой модели. Скольжение по X/Z здесь выключено: ползунок
                // двигает объект только по вертикали, боковой сдвиг был бы
                // неожиданным. height берём из фактической позиции, иначе
                // ползунок показывал бы высоту, которую модель не заняла.
                Vector3 p = target.position;
                ModelOverlapGuard.TryMove(target.gameObject, new Vector3(p.x, newHeight, p.z), false, out Vector3 applied);
                height = applied.y;
                overlapsDirty = true;
                RefreshSelectionMarker();
            }

            float rot = DrawSlider($"Поворот Y: {target.eulerAngles.y:0}°", target.eulerAngles.y, 0f, 360f,
                "Разворачивает модель вокруг вертикальной оси.");
            if (!Mathf.Approximately(Mathf.DeltaAngle(rot, target.eulerAngles.y), 0f))
            {
                target.rotation = Quaternion.Euler(0f, rot, 0f);
                overlapsDirty = true;
                RefreshSelectionMarker();
            }

            Vector3 scale = target.localScale;
            float sx = DrawSlider($"Размер X: {scale.x:0.000}", scale.x, 0.001f, 100f,
                "Масштаб модели по локальной оси X (ширина).");
            float sy = DrawSlider($"Размер Y: {scale.y:0.000}", scale.y, 0.001f, 100f,
                "Масштаб модели по локальной оси Y (высота).");
            float sz = DrawSlider($"Размер Z: {scale.z:0.000}", scale.z, 0.001f, 100f,
                "Масштаб модели по локальной оси Z (глубина).");
            if (!Mathf.Approximately(sx, scale.x) || !Mathf.Approximately(sy, scale.y) || !Mathf.Approximately(sz, scale.z))
            {
                target.localScale = new Vector3(sx, sy, sz);
                overlapsDirty = true;
                RefreshSelectionMarker();
            }
        }

        /// <summary>Переключатель между компонентами одной модели: родитель ↔ дочерний излучатель.</summary>
        private void DrawComponentTabs()
        {
            if (selectionGroup.Count <= 1) return;
            GUILayout.Space(4);
            GUILayout.Label("КОМПОНЕНТЫ МОДЕЛИ", sectionStyle);
            const int perRow = 2;
            for (int row = 0; row * perRow < selectionGroup.Count; row++)
            {
                GUILayout.BeginHorizontal();
                for (int col = 0; col < perRow; col++)
                {
                    int index = row * perRow + col;
                    if (index >= selectionGroup.Count) break;
                    bool isFocused = index == focusedComponentIndex;
                    if (GUILayout.Button(selectionTabLabels[index], isFocused ? activeButtonStyle : buttonStyle))
                    {
                        QueueFocusedComponent(selectionGroup[index]);
                        QueueParticleList(false);
                    }
                }
                GUILayout.EndHorizontal();
            }
        }

        private void DrawInspectionBlock(Component component, bool detailed)
        {
            if (component is not IInspectable inspector) return;
            GUILayout.BeginVertical(cardStyle);
            GUILayout.Label($"{inspector.InspectorTitle} — {component.name}", sectionStyle);
            if (detailed) DrawProperties(inspector);
            else
            {
                GUILayout.Label(inspector.InspectorSummary, mutedStyle);
                if (GUILayout.Button("Открыть", buttonStyle))
                {
                    QueueFocusedComponent(component);
                    QueueParticleList(false);
                }
            }
            GUILayout.EndVertical();
        }

        private void DrawProperties(IInspectable target)
        {
            fields.Clear();
            target.DescribeProperties(fields);
            foreach (InspectField field in fields)
            {
                float value = field.Value;
                switch (field.Kind)
                {
                    case InspectFieldKind.Header: GUILayout.Label(field.Label, sectionStyle); continue;
                    case InspectFieldKind.Info: GUILayout.Label(field.Label, mutedStyle); continue;
                    case InspectFieldKind.Slider:
                    case InspectFieldKind.IntSlider:
                        value = DrawSlider($"{field.Label}: {field.Value.ToString(field.Format)}", field.Value,
                            Mathf.Min(field.Min, field.Value), Mathf.Max(field.Max, field.Value), field.Hint);
                        if (field.Kind == InspectFieldKind.IntSlider) value = Mathf.Round(value);
                        break;
                    case InspectFieldKind.Toggle:
                        value = GUILayout.Toggle(field.BoolValue, field.Label, buttonStyle) ? 1f : 0f;
                        break;
                    case InspectFieldKind.Choice:
                        GUILayout.Label(field.Label, labelStyle);
                        value = GUILayout.SelectionGrid(field.IntValue, field.Options, field.Options.Length, buttonStyle);
                        break;
                    case InspectFieldKind.Button:
                        if (GUILayout.Button(field.Label, buttonStyle)) target.ApplyProperties(new InspectData(field.Id, 1f));
                        continue;
                }
                if (!Mathf.Approximately(value, field.Value)) target.ApplyProperties(new InspectData(field.Id, value));
            }
        }

        private void EnsureStyles()
        {
            // не сносится при смене сцены
            if (panelStyle != null && panelBackgroundTex != null) return;
            ClearGuiTextures();

            panelBackgroundTex = MakeBorderedTexture(new Color(0.055f, 0.082f, 0.125f, 0.94f), new Color(0.15f, 0.90f, 1f, 0.35f));
            panelStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = panelBackgroundTex },
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(12, 12, 12, 12)
            };

            cardStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = MakeBorderedTexture(new Color(0.085f, 0.125f, 0.185f, 0.92f), new Color(0.70f, 0.88f, 1f, 0.12f)) },
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(10, 10, 8, 8),
                margin = new RectOffset(0, 0, 3, 3)
            };

            titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 15,
                fontStyle = FontStyle.Bold,
                normal = { textColor = SelectionColor },
                margin = new RectOffset(0, 0, 2, 0)
            };

            sectionStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.55f, 0.86f, 0.96f, 1f) },
                margin = new RectOffset(0, 0, 0, 4)
            };

            labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                wordWrap = true,
                normal = { textColor = new Color(0.92f, 0.95f, 0.98f, 1f) },
                margin = new RectOffset(0, 0, 1, 1)
            };

            mutedStyle = new GUIStyle(labelStyle)
            {
                fontSize = 11,
                normal = { textColor = new Color(0.65f, 0.74f, 0.84f, 1f) }
            };
            // У текста нет интерактивной подсветки; hover оставляем только кнопкам и ползункам.
            DisableTextHighlight(titleStyle);
            DisableTextHighlight(sectionStyle);
            DisableTextHighlight(labelStyle);
            DisableTextHighlight(mutedStyle);

            Texture2D btnNormal = MakeBorderedTexture(new Color(0.11f, 0.165f, 0.245f, 1f), new Color(0.45f, 0.72f, 0.95f, 0.28f));
            Texture2D btnHover = MakeBorderedTexture(new Color(0.15f, 0.23f, 0.34f, 1f), new Color(0.15f, 0.90f, 1f, 0.65f));
            Texture2D btnActive = MakeBorderedTexture(new Color(0.18f, 0.30f, 0.44f, 1f), SelectionColor);
            Texture2D btnOn = MakeBorderedTexture(new Color(0.09f, 0.30f, 0.40f, 1f), SelectionColor);

            buttonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleCenter,
                border = new RectOffset(1, 1, 1, 1),
                padding = new RectOffset(10, 10, 6, 6),
                margin = new RectOffset(2, 2, 2, 2),
                normal = { background = btnNormal, textColor = new Color(0.92f, 0.96f, 1f, 1f) },
                hover = { background = btnHover, textColor = Color.white },
                active = { background = btnActive, textColor = Color.white },
                focused = { background = btnNormal, textColor = Color.white },
                onNormal = { background = btnOn, textColor = Color.white },
                onHover = { background = btnHover, textColor = Color.white },
                onActive = { background = btnActive, textColor = Color.white },
                onFocused = { background = btnOn, textColor = Color.white }
            };

            activeButtonStyle = new GUIStyle(buttonStyle)
            {
                fontStyle = FontStyle.Bold,
                normal = { background = btnOn, textColor = Color.white },
                hover = { background = btnHover, textColor = Color.white }
            };

            sliderStyle = new GUIStyle(GUI.skin.horizontalSlider)
            {
                fixedHeight = 14f,
                border = new RectOffset(0, 0, 0, 0),
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 2, 4),
                normal = { background = MakeSliderTrackTexture(new Color(0.045f, 0.07f, 0.11f, 1f), new Color(0.30f, 0.60f, 0.80f, 0.45f)) }
            };

            Texture2D thumbNormal = MakeBorderedTexture(SelectionColor, new Color(0.85f, 0.98f, 1f, 0.9f));
            Texture2D thumbHover = MakeBorderedTexture(new Color(0.50f, 0.95f, 1f, 1f), Color.white);
            sliderThumbStyle = new GUIStyle(GUI.skin.horizontalSliderThumb)
            {
                fixedWidth = 12f,
                fixedHeight = 14f,
                border = new RectOffset(1, 1, 1, 1),
                normal = { background = thumbNormal },
                hover = { background = thumbHover },
                active = { background = thumbHover },
                focused = { background = thumbNormal }
            };

            scrollbarStyle = new GUIStyle(GUI.skin.verticalScrollbar)
            {
                fixedWidth = 8f,
                border = new RectOffset(0, 0, 0, 0),
                normal = { background = MakeSolidTexture(new Color(0.04f, 0.06f, 0.09f, 0.55f)) }
            };

            scrollbarThumbStyle = new GUIStyle(GUI.skin.verticalScrollbarThumb)
            {
                fixedWidth = 8f,
                border = new RectOffset(0, 0, 0, 0),
                normal = { background = MakeSolidTexture(new Color(0.22f, 0.52f, 0.68f, 0.75f)) },
                hover = { background = MakeSolidTexture(SelectionColor) },
                active = { background = MakeSolidTexture(SelectionColor) }
            };
        }

        private static void DisableTextHighlight(GUIStyle style)
        {
            Color color = style.normal.textColor;
            style.hover.textColor = color;
            style.active.textColor = color;
            style.focused.textColor = color;
            style.onNormal.textColor = color;
            style.onHover.textColor = color;
            style.onActive.textColor = color;
            style.onFocused.textColor = color;
        }

        private Texture2D MakeSolidTexture(Color color)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            t.SetPixel(0, 0, color);
            t.Apply();
            guiTextures.Add(t);
            return t;
        }

        private Texture2D MakeBorderedTexture(Color fill, Color border)
        {
            var t = new Texture2D(3, 3, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 3; x++)
                    t.SetPixel(x, y, x == 1 && y == 1 ? fill : border);
            t.Apply();
            guiTextures.Add(t);
            return t;
        }

        private Texture2D MakeSliderTrackTexture(Color fill, Color border)
        {
            var t = new Texture2D(1, 14, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            for (int y = 0; y < 14; y++)
            {
                Color c = Color.clear;
                if (y == 5 || y == 8) c = border;
                else if (y == 6 || y == 7) c = fill;
                t.SetPixel(0, y, c);
            }
            t.Apply();
            guiTextures.Add(t);
            return t;
        }

        private void ClearGuiTextures()
        {
            for (int i = 0; i < guiTextures.Count; i++)
                if (guiTextures[i] != null) Destroy(guiTextures[i]);
            guiTextures.Clear();
            panelBackgroundTex = null;
            panelStyle = null;
        }
    }

    /// <summary>Creates a useful default showcase when a scene has radiation sources but no configured field.</summary>
    public static class RadiationFeatureBootstrap
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void CreateDefaults()
        {
            if (UnityEngine.Object.FindAnyObjectByType<RadiationSandboxController>() == null)
            {
                var controller = new GameObject("Radiation Sandbox Controller");
                controller.AddComponent<RadiationSandboxController>();
            }
        }
    }
}
