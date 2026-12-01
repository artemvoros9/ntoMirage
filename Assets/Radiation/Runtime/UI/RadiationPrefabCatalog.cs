using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>
    /// Authoritative prefab references used by the runtime placement UI.
    /// Сами ссылки должны указывать на префабы (GameObject). Ссылка типа
    /// "Prefab" в поле GameObject Unity считает несовпадением типов: в редакторе
    /// она превращается в объект-призрак (любое обращение к нему кидает
    /// MissingReferenceException), а в сборке — в обычный null. Поэтому такие
    /// ссылки проверяются через <see cref="IsUsable"/>, а не только через
    /// сравнение с null.
    /// </summary>
    [CreateAssetMenu(menuName = "Radiation/Prefab Catalog", fileName = "RadiationPrefabCatalog")]
    public sealed class RadiationPrefabCatalog : ScriptableObject
    {
        /// <summary>Имя ресурса: файл лежит в Assets/Resources/RadiationPrefabCatalog.asset.</summary>
        public const string ResourcePath = "RadiationPrefabCatalog";

        public GameObject barrier;
        public GameObject leadWall;
        public GameObject lead;
        public GameObject mirror;
        public GameObject magnet;
        public GameObject dosimeter;
        public GameObject source;

        public GameObject Get(RadiationSandboxController.PlacementKind kind) =>
            TryGet(kind, out GameObject prefab) ? prefab : null;

        public bool TryGet(RadiationSandboxController.PlacementKind kind, out GameObject prefab)
        {
            prefab = FieldFor(kind);
            return IsUsable(prefab);
        }

        public GameObject FieldFor(RadiationSandboxController.PlacementKind kind) => kind switch
        {
            RadiationSandboxController.PlacementKind.OpaqueBarrier => barrier,
            RadiationSandboxController.PlacementKind.LeadWall => leadWall,
            RadiationSandboxController.PlacementKind.Lead => lead,
            RadiationSandboxController.PlacementKind.Mirror => mirror,
            RadiationSandboxController.PlacementKind.Magnet => magnet,
            RadiationSandboxController.PlacementKind.Dosimeter => dosimeter,
            RadiationSandboxController.PlacementKind.Source => source,
            _ => null
        };

        /// <summary>Присваивает модель для вида размещения (используется редактором и тестами).</summary>
        public void Set(RadiationSandboxController.PlacementKind kind, GameObject prefab)
        {
            switch (kind)
            {
                case RadiationSandboxController.PlacementKind.OpaqueBarrier: barrier = prefab; break;
                case RadiationSandboxController.PlacementKind.LeadWall: leadWall = prefab; break;
                case RadiationSandboxController.PlacementKind.Lead: lead = prefab; break;
                case RadiationSandboxController.PlacementKind.Mirror: mirror = prefab; break;
                case RadiationSandboxController.PlacementKind.Magnet: magnet = prefab; break;
                case RadiationSandboxController.PlacementKind.Dosimeter: dosimeter = prefab; break;
                case RadiationSandboxController.PlacementKind.Source: source = prefab; break;
            }
        }

        /// <summary>
        /// Перечисляет виды размещения без рабочей модели: "Зеркало, Магнит".
        /// null означает, что каталог настроен полностью.
        /// </summary>
        public string DescribeMissing()
        {
            string missing = null;
            foreach (var kind in RadiationSandboxController.MenuKinds)
            {
                if (TryGet(kind, out _)) continue;
                string label = RadiationSandboxController.LabelOf(kind);
                missing = missing == null ? label : missing + ", " + label;
            }
            return missing;
        }

        /// <summary>
        /// Проверяет, что ссылка пригодна для Instantiate. Обычное сравнение с null
        /// не годится: объект-призрак из битой сериализации не равен null, но любое
        /// обращение к его transform кидает MissingReferenceException.
        /// </summary>
        public static bool IsUsable(GameObject prefab)
        {
            if (ReferenceEquals(prefab, null) || prefab == null) return false;
            try
            {
                return prefab.transform != null;
            }
            catch (System.Exception)
            {
                return false;
            }
        }
    }
}