using UnityEngine;

namespace HybridPlant
{
    /// <summary>PV farm twin: panel glow follows AC output, inverter status lamp.</summary>
    public class SolarFarmView : MonoBehaviour
    {
        public Renderer[] panels;
        public Material panelMaterial;
        public Renderer inverterLamp;
        public Renderer inverterBody;

        Material _runtimePanel;
        static readonly int Emission = Shader.PropertyToID("_EmissionColor");

        void Start()
        {
            if (panelMaterial == null || panels == null) return;
            _runtimePanel = new Material(panelMaterial);
            _runtimePanel.EnableKeyword("_EMISSION");
            foreach (var r in panels) if (r != null) r.sharedMaterial = _runtimePanel;
        }

        void Update()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null) return;
            var sol = pc.State.solar;
            float frac = Mathf.Clamp01(sol.acPower / (sol.ratedKWp * 0.85f));
            if (_runtimePanel != null)
                _runtimePanel.SetColor(Emission, new Color(0.08f, 0.22f, 0.7f) * (0.02f + 0.22f * frac));

            if (inverterLamp != null)
            {
                if (!sol.inverterOnline) MatUtil.SetLamp(inverterLamp, Palette.Crit, 3f * MatUtil.Blink(2.5f));
                else if (!pc.State.IsClosed(PlantIds.CB_PV)) MatUtil.SetLamp(inverterLamp, Palette.Warn, 2f);
                else if (sol.acPower > 1f) MatUtil.SetLamp(inverterLamp, Palette.Ok, 2f);
                else MatUtil.SetLamp(inverterLamp, Palette.Off, 0.5f);
            }
            if (inverterBody != null)
                MatUtil.SetEmission(inverterBody, Palette.Crit, sol.inverterOnline ? 0f : 0.6f * MatUtil.Blink(1.2f));
        }
    }
}
