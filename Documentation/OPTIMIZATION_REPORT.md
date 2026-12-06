# Аудит оптимизации ntoMirage

Дата: 06.12.2026  
Unity: **6000.5.6f1**, URP **17.5.0**  
Проверены `Assets`, `ProjectSettings`, `Packages`, сцены, префабы и runtime-код. Изменения в проект не вносились; этот файл — результат аудита.

## Краткий итог

Главные узкие места:

1. UI-контроллер выполняет полные сканы сцены и физические проверки во время перетаскивания.
2. При изменении трансформации выбранного объекта outline уничтожается и создаётся заново.
3. PC URP форсирует depth/opaque texture и полноэкранный SSAO-проход, хотя проект их практически не использует.
4. В `Assets/3d-models` лежит около **492,7 МБ**, из них примерно **383,1 МБ (32 файла)** не имеют ссылок из сцен, префабов или материалов.
5. Карты нормалей/масок импортированы как обычные sRGB-текстуры.
6. В проекте есть неиспользуемые пакеты, тестовые/missing volume-компоненты и дублирующиеся материалы.

Ожидаемый эффект после первоочередных исправлений: заметное уменьшение GC/CPU-spikes при работе UI, снижение GPU frame time при включённой PC-графике и уменьшение проекта/Library на сотни мегабайт.

---

## Приоритет P0 — исправить в первую очередь

### 1. Убрать сканы `FindObjectsByType<MonoBehaviour>()` из интерактивного пути

**Файл:** `Assets/Radiation/Runtime/UI/RadiationSandboxController.cs:224-235, 301-331, 333-357`

`HasExternalOverlap()` и `ResolveAllObjectOverlaps()` вызывают `FindObjectsByType<MonoBehaviour>()`. В сцене с активными частицами это также перебирает каждый `RadiationParticle`. При нескольких источниках это тысячи объектов и временный массив.

**Что сделать:** вести реестр selectable/inspectable компонентов через `OnEnable/OnDisable`, либо хотя бы кэшировать список объектов и обновлять его только после создания/удаления объекта или загрузки сцены. Для новых размещённых объектов добавлять только их иерархию, а не повторять полный scan.

**Эффект:** высокий — меньше native scan, managed-аллокаций и hitch во время drag.

### 2. Не пересоздавать selection outline при движении слайдера

**Файл:** `RadiationSandboxController.cs:1418, 1427, 1441`; `SelectionHighlight.cs:16-83`

`RefreshSelectionMarker()` вызывается из `OnGUI` при изменении высоты, вращения или масштаба. Он уничтожает marker и создаёт новый набор GameObject/Renderer/MaterialPropertyBlock. При удержании слайдера это повторяется много раз.

Копии outline уже являются дочерними объектами исходных Renderer (`SelectionHighlight.cs:54-59`), поэтому они автоматически следуют за трансформацией.

**Что сделать:** при изменении позиции/вращения/масштаба оставить только `overlapsDirty = true`; пересоздавать marker только при смене выбранного объекта.

**Эффект:** высокий — устранение Destroy/Instantiate и GC-spikes во время редактирования.

### 3. Убрать повторные `Physics.SyncTransforms()`

**Файлы:** `RadiationSandboxController.cs:227, 325, 515-523, 588-591`; `ModelOverlapGuard.cs:122, 247`

За один пользовательский drag/place синхронизация может выполняться несколько раз. В `ResolveAllObjectOverlaps()` она вызывается внутри двойного цикла.

**Что сделать:** ввести `physicsDirty`; менять Transform без немедленного sync, затем выполнить один `Physics.SyncTransforms()` в конце пачки изменений. В `ResolveAllObjectOverlaps()` синхронизировать после прохода, а не после каждого перемещения. Перед проверкой использовать вариант API без повторного sync, если вызывающий уже выполнил его.

**Эффект:** высокий — меньше PhysX broadphase rebuild.

### 4. Ограничить overlap scan только dirty-событиями

**Файл:** `RadiationSandboxController.cs:66-68, 214-220, 301-331`

`ResolveAllObjectOverlaps()` запускается каждые 0,5 секунды даже если сцена не менялась. Внутри — до 3 проходов O(n²), `GetComponentsInChildren` для каждой пары и `ComputePenetration`.

**Что сделать:** запускать scan только при `overlapsDirty`, изменении/размещении объекта или загрузке сцены; кэшировать colliders каждого movement root; ограничить число проходов до необходимого.

**Эффект:** высокий в сценах с большим числом объектов.

### 5. Перенести физику из `OnGUI` в `Update`

**Файл:** `RadiationSandboxController.cs:1400-1443`

`ModelOverlapGuard.TryMove()` вызывается непосредственно при отрисовке IMGUI. `OnGUI` вызывается не один раз за кадр, а для Layout/Repaint и событий мыши, поэтому один drag может запускать физический solver несколько раз.

**Что сделать:** в `OnGUI` только записывать запрошенное значение; применять его один раз в `Update`/`LateUpdate`.

**Эффект:** высокий — предсказуемое число физических операций за кадр.

### 6. Перейти с `RaycastAll` на `RaycastNonAlloc`

**Файл:** `RadiationSandboxController.cs:655-676, 708-725`

`Physics.RaycastAll` создаёт массив, затем результаты сортируются лямбдой. Это происходит при каждом выборе/размещении.

**Что сделать:** использовать общий `RaycastHit[]` и `Physics.RaycastNonAlloc`, затем найти ближайший допустимый hit одним проходом без сортировки.

**Эффект:** средний — меньше аллокаций и CPU при выборе объектов.

---

## Приоритет P1 — runtime и UI

### 6а. Ограничить prewarm пула частиц при запуске

**Файл:** `Assets/Radiation/Runtime/Core/RadiationSource.cs:29, 47-48, 152-175, 177-185`

`Start()` вызывает `Prewarm(maxParticles)` и сразу создаёт столько `RadiationParticle` GameObject, сколько указано в лимите источника. По умолчанию это 500 на каждый источник, а UI допускает увеличение до 100000. Текущий `MaxPoolGrowthPerUpdate = 256` защищает только последующий рост пула, но не `Start()`.

**Что сделать:** отделить параметр `initialPoolSize` от `maxParticles`, например прогревать `min(maxParticles, 128)` при старте, а дальше расти небольшими порциями по фактической эмиссии. Для очень большого лимита перейти к отдельному представлению частиц без GameObject/Collider на каждую, если требования позволяют.

**Эффект:** высокий для startup latency и памяти при нескольких источниках или большом лимите; на стационарный FPS влияет только косвенно.

### 6б. Контролировать переполнение non-alloc physics буферов

**Файл:** `Assets/Radiation/Runtime/Core/RadiationParticle.cs:21-23, 407-408, 436-437, 541-542`

Для `OverlapSphereNonAlloc`, `SphereCastNonAlloc`, `OverlapCapsuleNonAlloc` используются буферы по 32 элемента. При большем количестве попаданий Unity возвращает не больше длины буфера, а код не обнаруживает переполнение: часть препятствий или дозиметров может игнорироваться. Дополнительно `CastBuffer`, `OverlapBuffer`, `VolumeBuffer` — глобальные статические массивы: не распараллеливать симуляцию частиц без перехода на отдельные буферы.

**Что сделать:** измерять долю кадров, когда `count == buffer.Length`; при такой ситуации увеличивать буферы для теста или разбивать запросы/сегменты по областям, а затем подобрать размер по нагрузочному сценарию.

**Эффект:** прежде всего корректность, при плотной сцене — предотвращение ошибочных пропусков столкновений.

### 7. Кэшировать строки и описание Inspector

**Файлы:** `RadiationSandboxController.cs:1099-1178, 1281-1282, 1470-1518`; `RadiationSource.cs:385-408`

IMGUI полностью строится на каждом событии. Форматирование `$"..."`, `ToString("0.0")`, `DescribeProperties()` и список частиц создают строки даже когда значения не изменились.

**Что сделать:** обновлять статистику/снапшот частиц 4–10 раз в секунду в `Update`, хранить готовые строки; `DescribeProperties()` вызывать только при dirty-флаге. В `DrawProperties` исправить диапазон слайдера: сейчас используется `Mathf.Min(field.Min, field.Value)` и `Mathf.Max(field.Max, field.Value)`, что меняет доступный диапазон относительно текущего значения; передавать реальные `field.Min/field.Max`.

**Эффект:** средний/высокий для UI с большим числом полей.

### 8. Закэшировать сценарии и убрать мелкие аллокации OnGUI

**Файл:** `RadiationSandboxController.cs:1284-1321`

Массивы `new string[] { ... }` создаются в каждом вызове `OnGUI`.

**Что сделать:** сделать `static readonly string[] ScenarioLabels` и `ScenarioNames`.

**Эффект:** низкий отдельно, но это бесплатное исправление.

### 9. Ограничить `FrameTimingManager.CaptureFrameTimings()`

**Файл:** `RadiationSandboxController.cs:181-195`

Capture выполняется каждый кадр, а значения читаются раз в 0,5 секунды.

**Что сделать:** вызывать только при видимом UI и, например, раз в 6–10 кадров перед чтением. В релизной сборке отключить `enableFrameTimingStats`, если телеметрия не нужна.

**Эффект:** средний/низкий.

### 10. Убрать `Process.GetCurrentProcess()` из runtime telemetry

**Файл:** `RadiationSandboxController.cs:116, 360-380`

Получение `TotalProcessorTime` через `Process` — дорогой системный вызов, а в `Awake` экземпляр не освобождается явно.

**Что сделать:** использовать `ProfilerRecorder` или отключить CPU-процент в release; если оставлять `Process`, создать один экземпляр и корректно Dispose в `OnDestroy`.

**Эффект:** средний для telemetry, низкий для игрового кадра.

### 11. Исправить некорректный/мёртвый UI-код

**Файл:** `RadiationSandboxController.cs:62, 199-203, 1135`

`sceneColliderCount` всегда присваивается `0`, но показывается пользователю как реальное число.

**Что сделать:** либо реально считать colliders с редким кэшем, либо убрать поле и текст `Коллайдеры 0`.

`HandleCameraNavigation()` (`:382-421`) нигде не вызывается; вместе с ним не используются `cameraInitialized`, `cameraPivot`, `cameraDistance`, `cameraYaw`, `cameraPitch`, `ShiftHeld`, `MouseWheel`, `IsPointerOverUi` и `UnityEngine.EventSystems`.

**Эффект:** низкий для FPS, высокий для поддерживаемости и уменьшения путаницы.

### 12. Не сканировать всю сцену после каждого размещения

**Файл:** `RadiationSandboxController.cs:333-357, 598`

После создания объекта сбрасывается `interactionCollidersReady = false`, из-за чего следующий кадр снова перебирает все `MonoBehaviour` и вызывает `GetComponentInChildren<Collider>`.

**Что сделать:** создать interaction handle только для нового instance; общий scan оставить только на загрузку сцены.

**Эффект:** средний.

### 13. Кэшировать `GetMovementTransform`/`IsModelRoot`

**Файл:** `RadiationSandboxController.cs:728-773`

`IsModelRoot()` вызывает `GetComponentsInChildren<MonoBehaviour>(true)` и `GetComponent<Camera/Light>` по каждому узлу. Метод используется из overlap/selection путей.

**Что сделать:** кэшировать movement root для компонента/инстанса и инвалидировать кэш при создании/удалении объекта или загрузке сцены.

**Эффект:** средний/высокий.

### 14. Свести две реализации overlap в один сервис

**Файлы:** `RadiationSandboxController.cs:239-299`; `ModelOverlapGuard.cs:50-281`

Контроллер и `ModelOverlapGuard` делают похожие проверки, но имеют разные допуски (`0.0001f` против `ContactTolerance = 0.02f`) и разные алгоритмы. Это даёт лишнюю работу и разное поведение при одинаковой геометрии.

**Что сделать:** оставить один сервис с единым broadphase/penetration policy.

**Эффект:** средний CPU, высокий эффект на корректность.

### 15. Упростить SelectionHighlight

**Файл:** `SelectionHighlight.cs:26-77, 147-175`

На каждый Renderer создаётся `Material[]`, а каждому копийному Renderer назначается `MaterialPropertyBlock`. Для одинакового цвета можно использовать общий материал и `sharedMaterial` при одном submesh.

Для SkinnedMesh `BakeMesh()` выполняется для каждой части каждый `LateUpdate` (`:161-163`).

**Что сделать:** использовать URP RenderObjects feature с override material и outline layer, либо обновлять baked mesh только при фактическом изменении анимации. Не пересоздавать outline на transform-слайдерах.

**Эффект:** средний/высокий на skinned-моделях.

---

## Приоритет P0/P1 — URP и GPU

### 16. Отключить лишние depth/opaque texture

**Файл:** `Assets/Settings/PC_RPAsset.asset:22-24`

Сейчас:

```yaml
m_RequireDepthTexture: 1
m_RequireOpaqueTexture: 1
m_OpaqueDownsampling: 1
```

Поиск по проектным shader/hlsl не обнаружил чтения `_CameraDepthTexture` или `_CameraOpaqueTexture`. В пользовательских шейдерах используется только `_ScreenParams`.

**Что сделать:** выставить `m_RequireDepthTexture: 0` и `m_RequireOpaqueTexture: 0`. Если SSAO оставить, он сам запросит нужный depth input; после изменения обязательно проверить визуально.

**Эффект:** высокий — устранение лишних полноэкранных копирований и памяти.

### 17. Выключить или удешевить SSAO

**Файл:** `Assets/Settings/PC_Renderer.asset:61-86`

SSAO активен на полном разрешении: `m_Active: 1`, `Downsample: 0`, `Source: 1 (DepthNormals)`, `Samples: 1`, `BlurQuality: 0 (High)`, `Radius: 0.3`, `Intensity: 0.4`. Это вызывает DepthNormals prepass + SSAO + bilateral blur.

**Что сделать:** для песочницы сначала поставить `m_Active: 0`. Если AO необходимо: `Downsample: 1`, источник Depth вместо DepthNormals, Low/Kawase blur и низкое число samples.

**Эффект:** высокий, особенно на среднем GPU.

### 18. Снизить дорогие неиспользуемые возможности PC URP

**Файл:** `Assets/Settings/PC_RPAsset.asset`

Включены:

- `m_MainLightShadowmapResolution: 2048`, `m_ShadowCascadeCount: 4`, soft shadows high;
- дополнительные light shadows и cookies 2048;
- `m_SupportsLightCookies: 1`, `m_SupportsLightLayers: 1`;
- reflection probe blending/box projection/atlas;
- lens flare support.

Фактически в сценах один Directional Light, нет ReflectionProbe, дополнительных Lights и LensFlare; у Directional Light тени отключены (`m_Shadows.m_Type: 0`).

**Что сделать:** отключить неиспользуемые фичи и снизить shadow settings до 1024/2 cascades, либо полностью выключить shadows, если это художественно приемлемо. Перед изменением проверить визуальный результат.

**Эффект:** высокий при включённых тенях, средний по shader variants/build size.

### 19. Согласовать мобильный профиль

**Файл:** `Assets/Settings/Mobile_RPAsset.asset`

Мобильный ассет уже лучше: depth/opaque texture выключены, `m_RenderScale: 0.8`, одна cascade, no soft shadows. Можно снизить `m_ShadowDistance: 50` до 20–25 для маленькой сцены.

**Что сделать:** оставить `m_RequireDepthTexture: 0`, `m_RequireOpaqueTexture: 0`; проверить `m_ShadowDistance: 20–25` на целевом устройстве и не включать дополнительные light shadows без измерений.

**Эффект:** низкий/средний на мобильных устройствах.

### 20. Исправить `GraphicsSettings` stripping

**Файл:** `ProjectSettings/GraphicsSettings.asset`

`m_InstancingStripping: 2` оставляет все instancing variants. Также оставлены все lightmap/fog варианты, хотя в сценах нет lightmaps и fog.

**Что сделать:** после проверки shader usage использовать Strip Unused; выключить ненужные fog/lightmap variants. Для общих материалов включить instancing variants, если требуется GPU instancing.

**Эффект:** средний для размера билда/времени компиляции; для FPS — зависит от материалов.

---

## Приоритет P1 — ассеты и импорт

### 20а. Удалить лишние слои/модули из collisionMask после введения слоёв

**Файл:** `Assets/prevab/Излучатель 1.prefab` и runtime-свойство `RadiationSource.CollisionMask`

Сейчас `collisionMask.m_Bits: 4294967295`, то есть каждый particle query потенциально рассматривает все 32 слоя. В `ProjectSettings/TagManager.asset` фактически используются только стандартные Default/TransparentFX/Ignore Raycast/Water/UI, специальных радиационных слоёв нет.

**Что сделать:** добавить отдельные слои для radiation surfaces/volumes/particles и назначить маску источникам только на нужные слои. Важно не включать слой собственных particle colliders и проверить interaction/volume scenarios после миграции.

**Эффект:** средний при большом количестве colliders; также упрощает диагностику столкновений.


### 21. Удалить 32 неиспользуемые текстуры

**Папка:** `Assets/3d-models/Textures`

Всего около 49 текстурных файлов и 492,7 МБ. По GUID-ссылкам используются 17 файлов (около 109 МБ), 32 не используются (около 383,1 МБ). Примеры:

- `clean_asphalt_nor_gl_4k.exr`
- `clean_asphalt_disp_4k.png`
- `green_metal_rust_disp_4k.png`
- `concrete_wall_005_nor_gl_4k.exr`
- `metal_plate_*_4k.*`
- `blue_metal_plate_*_4k.*`
- `plastered_wall_03_nor_gl_4k.exr`
- `rusty_metal_04_nor_gl_4k.exr`

**Что сделать:** удалить после визуальной проверки, либо вынести референсные исходники из `Assets` в отдельный архив/Documentation. Не удалять по одному имени без проверки GUID: используемые файлы перечислены в аудите.

**Эффект:** высокий для размера репозитория, импорта и Library; почти не влияет на текущий FPS.

### 22. Исправить типы карт и sRGB

**Проверенные файлы:** `rusty_metal_04_nor_gl_2k.exr.meta`, `concrete_wall_003_nor_gl_2k.exr.meta`, `cracked_concrete_wall_disp_2k.png.meta` и остальные карты.

Сейчас нормали/roughness/metal/displacement импортированы с `textureType: 0`; многие имеют `sRGBTexture: 1`. Это неверно для data maps и может увеличивать память EXR.

**Что сделать:** через TextureImporter в Editor script (предпочтительно, а не ручной YAML):

- normal map: `textureType = NormalMap`, `sRGBTexture = false`;
- roughness/metal/displacement: `sRGBTexture = false`;
- albedo/color: оставить `sRGBTexture = true`;
- проверить compression/platform overrides после reimport.

Начать с реально используемых normal/data maps, затем открыть сцены 2 и 3 и проверить освещение/материалы до удаления старых импортов.

**Эффект:** высокий для корректности освещения и VRAM.

### 23. Снизить разрешение текстур

Все meta имеют `maxTextureSize: 2048`, включая карты для небольшой песочницы. Для большинства объектов достаточно 1024, для мелких деталей 512.

**Что сделать:** выставить через `TextureImporter` platform overrides: albedo стен — 1024; normal/data — 1024 или 512; сохранить 2048 только если конкретный объект занимает большую часть экрана. Включить streaming для действительно крупных используемых текстур или отключить streaming global setting, если потоковая загрузка не нужна. После reimport проверить VRAM и mip transitions.

**Эффект:** средний/высокий по VRAM и загрузке.

### 24. Оптимизировать FBX импорт

**Файлы:** все 9 `Assets/3d-models/**/*.fbx.meta`

У статических пропов включены `importAnimation: 1`, Generic animation, `importCameras: 1`, `importLights: 1`, `importBlendShapes: 1`, `importVisibility: 1`, хотя в проекте нет Animator/SkinnedMeshRenderer.

**Что сделать:** отключить animation/cameras/lights/blend shapes/visibility, включить mesh compression Medium, включить optimize game objects только после проверки иерархии.

**Эффект:** средний для импорта/памяти/размера билда.

### 25. Упростить MeshCollider и collision layers

**Файл:** `Assets/prevab/Арматура.prefab`

У корневого объекта есть невыпуклый MeshCollider (`m_Convex: 0`), а `RadiationSource.collisionMask` по умолчанию — все слои (`m_Bits: 4294967295`).

**Что сделать:** заменить MeshCollider на Box/Capsule или Convex; завести отдельные слои `RadiationSurface`, `RadiationVolume`, `RadiationParticle` и ограничить collisionMask только нужными слоями.

**Эффект:** средний/высокий при активной эмиссии.

### 26. Устранить дубли материалов

В `Textures/plastered_wall_03_4k.blend/Materials` есть пять почти идентичных материалов `... 1.mat`–`... 5.mat`, которые используют одну и ту же albedo-текстуру. Есть также пустой `plastered_wall_03_diff_4k.mat`.

**Что сделать:** оставить один материал, переназначить ссылки в prefab/scene через Unity Editor, затем удалить дубли после проверки. Включить GPU instancing для общего материала, если меши совместимы.

**Эффект:** средний — меньше material state/draw calls и проще сопровождение.

### 27. Отключить Parallax, если он не нужен

**Материалы:** `Concrete wall/*/New Material.mat`, `Lead_wala/textures/New Material.mat`

Включён `_PARALLAXMAP`, при этом `_Parallax: 0.005`; в lead material в `_ParallaxMap` назначена metal-карта. Для такой малой глубины эффект почти незаметен, но variant и texture sample остаются.

**Что сделать:** убрать `_PARALLAXMAP`, очистить `_ParallaxMap`, оставить normal map. Проверить визуально стены после изменения.

**Эффект:** средний по fragment shader cost.

---

## Приоритет P2 — сцены, пакеты, чистота проекта

### 28. Исправить статические флаги и occlusion

**Сцены:** `Assets/Scenes/1.unity`, `2.unity`, `3.unity`

`m_StaticEditorFlags: 2147483647` стоит на Camera, а геометрия и prefab-инстансы имеют `0`. При этом камеры имеют `m_OcclusionCulling: 1`, но `m_OcclusionCullingData: {fileID: 0}` — bake данных нет.

**Что сделать:** снять static flags с Camera; для неподвижного окружения включить только нужные static-флаги; либо запечь occlusion, либо выключить occlusion culling в маленьких сценах.

**Эффект:** низкий/средний сейчас, больше при росте сцен.

### 29. Удалить неиспользуемые пакеты после проверки зависимостей

В `Packages/manifest.json` присутствуют `com.unity.visualscripting`, `com.unity.timeline`, `com.unity.multiplayer.center`, `com.unity.collab-proxy`, `com.unity.ai.navigation` и модули terrain/cloth/vehicles/xr/video и др. По исходникам `Assets` не найдены использования Timeline, NavMesh, Video, Cloth, Terrain, Tilemap, XR, VFX и Playables.

**Что сделать:** создать отдельную ветку/копию, удалить явно неиспользуемые packages и открыть все сцены. Не удалять `com.unity.modules.particlesystem`: он используется в `SelectionHighlight` через `ParticleSystemRenderer`. Также не удалять Input System, URP и UI.

**Эффект:** средний для времени импорта/размера Library и сборки; мало влияет на runtime FPS.

### 30. Очистить Volume profiles и missing references

**Файлы:** `Assets/Settings/DefaultVolumeProfile.asset`, `SampleSceneProfile.asset`

`DefaultVolumeProfile` содержит тестовые/missing компоненты (`CopyPasteTestComponent*`, `TestVolume`, `OasisFogVolumeComponent`, `OutlineVolumeComponent` и др.). В `Editor.log` есть missing prefab GUID `b85ae8aef8243074f8c70dd0248ebe27`. Камеры всех сцен имеют `m_RenderPostProcessing: 0`, поэтому пост-эффекты сейчас не выполняются; профили всё равно стоит очистить от тестовых/битых компонентов перед дальнейшей настройкой.

**Что сделать:** удалить битые/тестовые компоненты, оставить только необходимые Bloom/Tonemapping/ColorAdjustments; найти и удалить/восстановить missing prefab. Если post-processing не планируется — не держать сложные профили в RP asset.

**Эффект:** низкий/средний, но важно для стабильности и чистоты билда.

### 31. Уменьшить `maximumDosimeters`

**Файл:** `RadiationDosimeterField.cs:15-16`; сцены 2/3 сериализуют `maximumDosimeters: 100000`, при фактическом `dosimeterCount: 81`.

Сам лимит не создаёт 100000 объектов автоматически, но позволяет случайно построить огромную сетку через UI.

**Что сделать:** поставить production limit, например 1000–5000, а stress-test делать отдельной конфигурацией.

**Эффект:** профилактический; защищает от случайного OOM/долгого `Rebuild`.

### 32. Синхронизировать поведение UI toggle

**Файл:** `RadiationUiModuleToggle.cs:45-50`; `RadiationSandboxController.cs:141-153`

F2 отключает `controller.enabled`, а `OnDisable` сбрасывает pause/selection/placement и может менять `Time.timeScale`, хотя лог сообщает «simulation continues».

**Что сделать:** разделить «UI visible» и жизненный цикл контроллера либо не сбрасывать состояние симуляции в `OnDisable` UI-модуля.

**Эффект:** в основном корректность, не FPS.

---

## Рекомендуемый порядок работ

1. Снять baseline: Unity Profiler + Memory Profiler, GPU timings на сцене 2 при 0/500/1000 частицах; записать `Radiation.FixedStep`, `Physics.SyncTransforms`, GC Alloc, Render Thread.
2. Исправить пункты 1–6 (сканы, outline, sync, overlap и физика из OnGUI).
3. Отключить PC SSAO и depth/opaque texture; повторить GPU capture.
4. Настроить collision layers и заменить невыпуклый MeshCollider.
5. Удалить 383 МБ неиспользуемых текстур после проверки GUID и исправить импорт data maps.
6. Объединить материалы и отключить Parallax.
7. Почистить Volume profiles и missing prefab references.
8. Только после профилирования удалить пакеты и менять shader stripping.
9. Запустить все три сцены в Editor и сделать standalone build; сравнить CPU/GPU/VRAM и размер билда до/после.

## Что не следует делать вслепую

- Не удалять текстуры только по названию: сначала проверять GUID-ссылки.
- Не менять collision layers без обновления `RadiationSource.collisionMask` и теста взаимодействий.
- Не выключать Depth/SSAO без GPU/визуальной проверки, если в будущем появятся эффекты, читающие depth.
- Не удалять пакеты массово в основной ветке: сначала сделать копию проекта и открыть все сцены.
- Не применять ручные YAML-правки TextureImporter массово без reimport через Unity Editor.
