#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace RadiationSimulation.EditorTools
{
    /// <summary>
    /// Починка каталога префабов, из которого меню «Добавить объект» берёт модели.
    ///
    /// Ссылки на префабы в поле типа GameObject должны указывать на корневой
    /// GameObject префаба. Ссылка вида {fileID: 100100000, guid: ...} — это
    /// ссылка на ассет-префаб целиком (тип "Prefab"): Unity 6 считает её
    /// несовпадением типов, в редакторе подставляет объект-призрак (любое
    /// обращение к нему кидает MissingReferenceException), а в сборке — null.
    /// Из-за этого размещение объектов из меню не работало.
    ///
    /// Инструмент перезаписывает такие поля через AssetDatabase, поэтому
    /// Unity сама сериализует корректные ссылки.
    /// </summary>
    public static class RadiationPrefabCatalogRepair
    {
        private const string CatalogPath = "Assets/Resources/RadiationPrefabCatalog.asset";

        private struct ModelEntry
        {
            public RadiationSandboxController.PlacementKind Kind;
            public string Guid;
            public string FallbackPath;
        }

        // GUID префабов из папки Assets/prevab: ссылки по GUID не ломаются при
        // переименовании файлов. FallbackPath — путь на случай, если префаб
        // переехал и GUID в базе ассетов не находится.
        private static readonly ModelEntry[] Models =
        {
            new ModelEntry { Kind = RadiationSandboxController.PlacementKind.OpaqueBarrier, Guid = "b85ae8aef8243074f8c70dd0248ebe27", FallbackPath = "Assets/prevab/бетоная стена.prefab" },
            new ModelEntry { Kind = RadiationSandboxController.PlacementKind.LeadWall, Guid = "1b9abd02aa1fa394fa09ce3eada99755", FallbackPath = "Assets/3d-models/свинцвая стена.prefab" },
            new ModelEntry { Kind = RadiationSandboxController.PlacementKind.Lead, Guid = "68c5da082b9eb4d42921ab7aa375579f", FallbackPath = "Assets/prevab/Арматура.prefab" },
            new ModelEntry { Kind = RadiationSandboxController.PlacementKind.Mirror, Guid = "6f8075c5a4c173948b285118279439ca", FallbackPath = "Assets/prevab/Зеркало 1 1.prefab" },
            new ModelEntry { Kind = RadiationSandboxController.PlacementKind.Magnet, Guid = "43ed0d93a9cdaa9459dc5ffca4a54a93", FallbackPath = "Assets/prevab/Магнит1 (2).prefab" },
            new ModelEntry { Kind = RadiationSandboxController.PlacementKind.Dosimeter, Guid = "84409d788c7849641aafe91d3c288975", FallbackPath = "Assets/prevab/ШАР 1.prefab" },
            new ModelEntry { Kind = RadiationSandboxController.PlacementKind.Source, Guid = "89dd69e9645dbbd41a98e0b5504c3bd6", FallbackPath = "Assets/prevab/Излучатель 1.prefab" }
        };

        [MenuItem("Tools/Radiation/Repair Prefab Catalog", false, 1)]
        public static void RepairFromMenu() => Repair(true);

        [MenuItem("Tools/Radiation/Validate Prefab Catalog", false, 2)]
        public static void ValidateFromMenu() => Validate(true);

        /// <summary>
        /// Чинит каталог автоматически после перезагрузки домена: меню размещения
        /// не должно зависеть от того, догадался ли кто-то нажать пункт меню.
        /// </summary>
        [InitializeOnLoadMethod]
        private static void RepairOnEditorLoad()
        {
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                Repair(false);
            };
        }

        /// <summary>Присваивает префабы сломанным/пустым записям каталога.</summary>
        public static bool Repair(bool verbose)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<RadiationPrefabCatalog>(CatalogPath);
            if (catalog == null)
            {
                if (verbose) Debug.LogError($"Каталог префабов не найден: {CatalogPath}", catalog);
                return false;
            }

            bool changed = false;
            foreach (ModelEntry entry in Models)
            {
                GameObject prefab = LoadPrefab(entry);
                if (prefab == null)
                {
                    Debug.LogError($"Префаб для «{RadiationSandboxController.LabelOf(entry.Kind)}» не найден (guid {entry.Guid}).", catalog);
                    continue;
                }
                if (RadiationPrefabCatalog.IsUsable(catalog.FieldFor(entry.Kind)))
                    continue; // рабочая ссылка: не перезаписываем выбор пользователя
                catalog.Set(entry.Kind, prefab);
                changed = true;
                if (verbose)
                    Debug.Log($"«{RadiationSandboxController.LabelOf(entry.Kind)}» → {AssetDatabase.GetAssetPath(prefab)}", catalog);
            }

            if (changed)
            {
                EditorUtility.SetDirty(catalog);
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
                Debug.Log("Каталог префабов исправлен: размещение объектов из меню снова работает.", catalog);
            }
            if (verbose || changed) Validate(false);
            return true;
        }

        /// <summary>Проверяет, что все виды размещения находят рабочую модель.</summary>
        public static bool Validate(bool verbose)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<RadiationPrefabCatalog>(CatalogPath);
            if (catalog == null)
            {
                Debug.LogError($"Каталог префабов не найден: {CatalogPath}", catalog);
                return false;
            }

            bool valid = true;
            foreach (ModelEntry entry in Models)
            {
                if (catalog.TryGet(entry.Kind, out GameObject prefab) && prefab != null)
                {
                    if (verbose)
                        Debug.Log($"OK «{RadiationSandboxController.LabelOf(entry.Kind)}» → {AssetDatabase.GetAssetPath(prefab)}", catalog);
                    continue;
                }
                valid = false;
                Debug.LogError($"«{RadiationSandboxController.LabelOf(entry.Kind)}» не назначен или ссылка повреждена.", catalog);
            }

            if (Resources.Load<RadiationPrefabCatalog>(RadiationPrefabCatalog.ResourcePath) == null)
            {
                valid = false;
                Debug.LogError(
                    $"Каталог не находится через Resources.Load(\"{RadiationPrefabCatalog.ResourcePath}\"): " +
                    "файл должен лежать в папке Resources.", catalog);
            }
            if (verbose && valid) Debug.Log("Каталог префабов корректен.", catalog);
            return valid;
        }

        private static GameObject LoadPrefab(ModelEntry entry)
        {
            string path = AssetDatabase.GUIDToAssetPath(entry.Guid);
            GameObject prefab = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab != null) return prefab;
            return AssetDatabase.LoadAssetAtPath<GameObject>(entry.FallbackPath);
        }
    }
}
#endif