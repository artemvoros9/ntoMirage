using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>
    /// Маркер вспомогательного коллайдера (ручка выбора мышью для объектов без
    /// собственной геометрии). Частицы такие коллайдеры игнорируют.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RadiationInteractionHandle : MonoBehaviour { }
}
