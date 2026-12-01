using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace RadiationSimulation.Tests
{
    /// <summary>
    /// Размещение объектов из меню в сцене. Тесты вызывают тот же метод, что и
    /// клик по сцене (<see cref="RadiationSandboxController.TryPlaceAt"/>),
    /// поэтому проверяют реальный путь: каталог префабов → Instantiate →
    /// посадка на поверхность → проверка пересечений.
    /// </summary>
    public sealed class RadiationPlacementPlayModeTests
    {
        private readonly List<GameObject> cleanup = new();
        private RadiationPrefabCatalog catalog;
        private RadiationSandboxController controller;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            catalog = Resources.Load<RadiationPrefabCatalog>(RadiationPrefabCatalog.ResourcePath);
            Assert.That(catalog, Is.Not.Null, "Каталог префабов не найден в Resources.");
            Assert.That(catalog.DescribeMissing(), Is.Null,
                "Каталог префабов не настроен: Tools → Radiation → Repair Prefab Catalog.");

            var controllerObject = new GameObject("Test Radiation Sandbox Controller");
            cleanup.Add(controllerObject);
            controller = controllerObject.AddComponent<RadiationSandboxController>();
            yield return null;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject target in cleanup)
                if (target != null) Object.Destroy(target);
            cleanup.Clear();
            controller = null;
        }

        [Test]
        public void TryPlaceAt_WithoutArmedKind_ReportsReason()
        {
            bool placed = controller.TryPlaceAt(null, Vector2.zero, out GameObject instance, out string message);
            Assert.That(placed, Is.False);
            Assert.That(instance, Is.Null);
            Assert.That(message, Is.Not.Empty, "Пользователь должен видеть, почему клик ничего не создал.");
        }

        [UnityTest]
        public IEnumerator Placement_CreatesModelAndRestsItOnFloor()
        {
            Camera camera = CreateCamera(new Vector3(0f, 5f, 0f), Quaternion.Euler(90f, 0f, 0f));
            CreateFloor();
            yield return null;

            controller.BeginPlacement(RadiationSandboxController.PlacementKind.OpaqueBarrier);
            bool placed = controller.TryPlaceAt(camera, camera.WorldToScreenPoint(Vector3.zero), out GameObject instance, out string message);
            if (instance != null) cleanup.Add(instance);

            Assert.That(placed, Is.True, message);
            Assert.That(instance, Is.Not.Null);
            Assert.That(controller.ActivePlacementKind, Is.EqualTo(RadiationSandboxController.PlacementKind.None),
                "После успешного размещения режим должен выключаться.");
            Assert.That(LowestColliderPoint(instance), Is.EqualTo(0f).Within(0.02f),
                "Модель должна стоять на поверхности пола, а не уходить под него.");
            Assert.That(controller.SelectedObject, Is.Not.Null, "Размещённый объект должен сразу выбираться.");
        }

        [UnityTest]
        public IEnumerator Placement_IgnoresDosimeterFieldSensors()
        {
            Camera camera = CreateCamera(new Vector3(0f, 5f, 0f), Quaternion.Euler(90f, 0f, 0f));
            CreateFloor();
            CreateFieldSensor(Vector3.zero);
            yield return null;

            controller.BeginPlacement(RadiationSandboxController.PlacementKind.OpaqueBarrier);
            bool placed = controller.TryPlaceAt(camera, camera.WorldToScreenPoint(Vector3.zero), out GameObject instance, out string message);
            if (instance != null) cleanup.Add(instance);

            Assert.That(placed, Is.True, "Датчик поля дозиметров не должен блокировать размещение: " + message);
            Assert.That(instance, Is.Not.Null);
        }

        [Test]
        public void HasExternalOverlap_IgnoresDosimeterFieldSensor()
        {
            CreateFloor();
            GameObject moving = CreateModelObstacle(Vector3.zero);
            CreateFieldSensor(Vector3.zero);

            Assert.That(RadiationSandboxController.HasExternalOverlap(moving.transform), Is.False,
                "Коллайдер дозиметра поля не должен считаться препятствием для размещения модели.");
        }

        [Test]
        public void HasExternalOverlap_RemainsTrueForStandaloneDosimeter()
        {
            GameObject moving = CreateModelObstacle(Vector3.zero);
            var sensor = new GameObject("Standalone Dosimeter");
            cleanup.Add(sensor);
            sensor.AddComponent<SphereCollider>().radius = 0.5f;
            sensor.AddComponent<RadiationDosimeter>();

            Assert.That(RadiationSandboxController.HasExternalOverlap(moving.transform), Is.True,
                "Одиночный дозиметр вне поля по-прежнему должен блокировать модель.");
            Assert.That(ModelOverlapGuard.Overlaps(moving), Is.True);
        }

        [UnityTest]
        public IEnumerator Update_DoesNotSeparateFieldSensorsFromModel()
        {
            GameObject moving = CreateModelObstacle(Vector3.zero);
            CreateFieldSensor(Vector3.zero);
            yield return null;
            yield return null;

            Assert.That(moving.transform.position, Is.EqualTo(Vector3.zero),
                "Ежекадровое разрешение перекрытий не должно выталкивать модель из датчика поля.");
            RadiationDosimeter sensor = cleanup[cleanup.Count - 1].GetComponentInChildren<RadiationDosimeter>();
            Assert.That(sensor.transform.position, Is.EqualTo(Vector3.zero),
                "Ежекадровое разрешение перекрытий не должно двигать измерительную сетку.");
            Assert.That(sensor.Selectable, Is.True, "Исключение из препятствий не должно отключать выбор.");
        }

        [UnityTest]
        public IEnumerator Update_StillSeparatesStandaloneDosimeterFromModel()
        {
            GameObject moving = CreateModelObstacle(Vector3.zero);
            var sensor = new GameObject("Standalone Dosimeter");
            cleanup.Add(sensor);
            sensor.AddComponent<SphereCollider>().radius = 0.5f;
            sensor.AddComponent<RadiationDosimeter>();
            yield return null;
            yield return null;

            Assert.That(RadiationSandboxController.HasExternalOverlap(moving.transform), Is.False,
                "Одиночный дозиметр и обычная модель должны быть раздвинуты контроллером.");
            Assert.That(moving.transform.position != Vector3.zero || sensor.transform.position != Vector3.zero, Is.True);
        }

        [UnityTest]
        public IEnumerator Dragging_StopsBeforeOtherModelInsteadOfEnteringIt()
        {
            CreateFloor();
            GameObject obstacle = CreateModelObstacle(new Vector3(0f, 0.25f, 0f));
            GameObject moving = new GameObject("Moving Model");
            moving.transform.position = new Vector3(-2f, 0.25f, 0f);
            cleanup.Add(moving);
            moving.AddComponent<BoxCollider>().size = new Vector3(0.8f, 0.5f, 0.8f);
            moving.AddComponent<AttenuatingRadiationBarrier>();
            yield return null;

            bool moved = ModelOverlapGuard.TryMove(moving, new Vector3(2f, 0.25f, 0f), out Vector3 applied);

            Assert.That(moved, Is.True, "Модель должна двигаться до границы препятствия.");
            Assert.That(applied.x, Is.LessThan(-0.35f), "Модель не должна заехать внутрь препятствия.");
            Assert.That(applied.x, Is.GreaterThan(-2f), "Модель должна пройти свободную часть пути.");
            Assert.That(ModelOverlapGuard.Overlaps(moving), Is.False, "Финальная позиция не должна пересекать другую модель.");
            Assert.That(obstacle, Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator Placement_RejectsOverlapWithOtherModelAndKeepsMode()
        {
            Camera camera = CreateCamera(new Vector3(0f, 5f, 0f), Quaternion.Euler(90f, 0f, 0f));
            CreateFloor();
            CreateModelObstacle(new Vector3(0.35f, 0.25f, 0f));
            yield return null;

            controller.BeginPlacement(RadiationSandboxController.PlacementKind.OpaqueBarrier);
            bool placed = controller.TryPlaceAt(camera, camera.WorldToScreenPoint(Vector3.zero), out GameObject instance, out string message);
            if (instance != null) cleanup.Add(instance);

            Assert.That(placed, Is.False, "Объект не должен появляться внутри другой модели.");
            Assert.That(instance, Is.Null);
            Assert.That(message, Is.Not.Empty);
            Assert.That(controller.ActivePlacementKind, Is.EqualTo(RadiationSandboxController.PlacementKind.OpaqueBarrier),
                "Отказ не должен сбрасывать режим размещения: пользователь кликает ещё раз.");
        }

        private Camera CreateCamera(Vector3 position, Quaternion rotation)
        {
            var cameraObject = new GameObject("Test Camera");
            cameraObject.transform.SetPositionAndRotation(position, rotation);
            cleanup.Add(cameraObject);
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.fieldOfView = 60f;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 100f;
            return camera;
        }

        private void CreateFloor()
        {
            var floor = new GameObject("Test Floor");
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            cleanup.Add(floor);
            floor.AddComponent<BoxCollider>().size = new Vector3(50f, 1f, 50f);
        }

        /// <summary>Датчик, созданный полем дозиметров: коллайдер + RadiationDosimeter под RadiationDosimeterField.</summary>
        private void CreateFieldSensor(Vector3 position)
        {
            var field = new GameObject("Test Dosimeter Field");
            cleanup.Add(field);
            // Поле выключено, чтобы Rebuild() не пересоздавал дочерние датчики в Start.
            field.AddComponent<RadiationDosimeterField>().enabled = false;

            var sensor = new GameObject("Dosimeter_000");
            sensor.transform.SetParent(field.transform, false);
            sensor.transform.position = position;
            sensor.AddComponent<SphereCollider>().radius = 0.5f;
            sensor.AddComponent<RadiationDosimeter>();
        }

        /// <summary>Чужая модель сцены: коллайдер и IInspectable, доступный для выбора.</summary>
        private GameObject CreateModelObstacle(Vector3 position)
        {
            var obstacle = new GameObject("Test Obstacle");
            obstacle.transform.position = position;
            cleanup.Add(obstacle);
            obstacle.AddComponent<BoxCollider>().size = new Vector3(0.8f, 0.5f, 0.8f);
            obstacle.AddComponent<AttenuatingRadiationBarrier>();
            return obstacle;
        }

        private static float LowestColliderPoint(GameObject instance)
        {
            float bottom = float.PositiveInfinity;
            foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
                if (collider != null && collider.enabled && !collider.isTrigger)
                    bottom = Mathf.Min(bottom, collider.bounds.min.y);
            return bottom;
        }
    }
}