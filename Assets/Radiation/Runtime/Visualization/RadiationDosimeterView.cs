using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>Colour feedback for a standalone receiver outside an instanced field.</summary>
    [RequireComponent(typeof(RadiationDosimeter))]
    public sealed class RadiationDosimeterView : MonoBehaviour
    {
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        private RadiationDosimeter dosimeter;
        private Renderer target;
        private MaterialPropertyBlock block;
        private float displayedDose;
        private float velocity;

        private void Awake()
        {
            dosimeter = GetComponent<RadiationDosimeter>();
            target = GetComponentInChildren<Renderer>();
            if (target == null) { enabled = false; return; }
            block = new MaterialPropertyBlock();
        }

        private void LateUpdate()
        {
            float dose = Mathf.Clamp01(dosimeter.Dose / dosimeter.DoseToRed);
            displayedDose = Mathf.SmoothDamp(displayedDose, dose, ref velocity, .24f);
            Color color = displayedDose < .5f
                ? Color.Lerp(new Color(.09f, .54f, 1f), new Color(.25f, .94f, .78f), displayedDose * 2f)
                : Color.Lerp(new Color(.25f, .94f, .78f), new Color(1f, .18f, .1f), displayedDose * 2f - 1f);
            block.SetColor(ColorId, color);
            block.SetColor(BaseColorId, color);
            block.SetColor(EmissionId, color * (.12f + displayedDose * .65f));
            target.SetPropertyBlock(block);
        }
    }
}
