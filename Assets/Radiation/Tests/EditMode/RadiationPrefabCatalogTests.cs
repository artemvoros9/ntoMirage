using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace RadiationSimulation.Tests
{
    /// <summary>
    /// Каталог префабов — единственный источник моделей для меню «Добавить
    /// объект». Регрессия: ссылки в asset были записаны как ссылки на
    /// ассет-префаб (fileID 100100000, тип "Prefab") в поля GameObject, Unity
    /// считала это несовпадением типов, и размещение объектов не работало.
    /// </summary>
    public sealed class RadiationPrefabCatalogTests
    {
        private const string CatalogPath = "Assets/Resources/RadiationPrefabCatalog.asset";

        private static readonly RadiationSandboxController.PlacementKind[] Kinds =
        {
            RadiationSandboxController.PlacementKind.OpaqueBarrier,
            RadiationSandboxController.PlacementKind.LeadWall,
            RadiationSandboxController.PlacementKind.Lead,
            RadiationSandboxController.PlacementKind.Mirror,
            RadiationSandboxController.PlacementKind.Magnet,
            RadiationSandboxController.PlacementKind.Dosimeter,
            RadiationSandboxController.PlacementKind.Source
        };

        [Test]
        public void Catalog_IsReachableThroughResources()
        {
            var catalog = Resources.Load<RadiationPrefabCatalog>(RadiationPrefabCatalog.ResourcePath);
            Assert.That(catalog, Is.Not.Null,
                "Bootstrap создаёт контроллер в рантайме и загружает каталог через Resources.Load.");
        }

        [Test]
        public void Catalog_HasUsablePrefabForEveryKind()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<RadiationPrefabCatalog>(CatalogPath);
            Assert.That(catalog, Is.Not.Null, $"Нет файла каталога: {CatalogPath}");
            Assert.That(catalog.DescribeMissing(), Is.Null,
                "Для части видов размещения ссылка пустая или повреждена. " +
                "Почините каталог: Tools → Radiation → Repair Prefab Catalog.");
        }

        [Test]
        public void Catalog_EntriesArePrefabAssets()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<RadiationPrefabCatalog>(CatalogPath);
            Assert.That(catalog, Is.Not.Null, $"Нет файла каталога: {CatalogPath}");
            foreach (RadiationSandboxController.PlacementKind kind in Kinds)
            {
                string label = RadiationSandboxController.LabelOf(kind);
                if (!catalog.TryGet(kind, out GameObject prefab))
                {
                    Assert.Fail($"«{label}»: ссылка на префаб отсутствует или повреждена.");
                    continue;
                }
                Assert.That(AssetDatabase.GetAssetPath(prefab), Is.Not.Empty,
                    $"«{label}»: ссылка ведёт не в ассет, а в объект сцены.");
                Assert.That(PrefabUtility.GetPrefabAssetType(prefab), Is.Not.EqualTo(PrefabAssetType.NotAPrefab),
                    $"«{label}»: ссылка должна указывать на префаб.");
            }
        }

        [Test]
        public void Labels_AreNonEmptyAndDistinct()
        {
            var seen = new System.Collections.Generic.HashSet<string>();
            foreach (RadiationSandboxController.PlacementKind kind in Kinds)
            {
                string label = RadiationSandboxController.LabelOf(kind);
                Assert.That(label, Is.Not.Empty);
                Assert.That(seen.Add(label), Is.True, $"Подпись «{label}» повторяется.");
            }
        }
    }
}