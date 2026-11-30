using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>Authoritative prefab references used by the runtime placement UI.</summary>
    [CreateAssetMenu(menuName = "Radiation/Prefab Catalog", fileName = "RadiationPrefabCatalog")]
    public sealed class RadiationPrefabCatalog : ScriptableObject
    {
        public GameObject barrier;
        public GameObject lead;
        public GameObject mirror;
        public GameObject magnet;
        public GameObject dosimeter;
        public GameObject source;

        public GameObject Get(RadiationSandboxController.PlacementKind kind) => kind switch
        {
            RadiationSandboxController.PlacementKind.OpaqueBarrier => barrier,
            RadiationSandboxController.PlacementKind.Lead => lead,
            RadiationSandboxController.PlacementKind.Mirror => mirror,
            RadiationSandboxController.PlacementKind.Magnet => magnet,
            RadiationSandboxController.PlacementKind.Dosimeter => dosimeter,
            RadiationSandboxController.PlacementKind.Source => source,
            _ => null
        };
    }
}
