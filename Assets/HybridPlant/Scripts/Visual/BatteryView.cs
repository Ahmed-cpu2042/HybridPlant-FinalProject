using UnityEngine;

namespace HybridPlant
{
    /// <summary>BESS twin: SoC gauge tower, LED strips (charge/discharge), thermal glow.</summary>
    public class BatteryView : MonoBehaviour
    {
        public Transform socFill;          // scaled on Y (pivot at bottom)
        public Renderer socFillRenderer;
        public Renderer[] ledStrips;
        public Renderer[] containers;
        public Spinner[] hvacFans;

        void Update()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null) return;
            var b = pc.State.battery;

            if (socFill != null)
            {
                var s = socFill.localScale;
                s.y = Mathf.Max(0.001f, b.soc / 100f);
                socFill.localScale = s;
            }
            if (socFillRenderer != null)
            {
                Color c = b.soc < 20f ? Palette.Crit : b.soc < 45f ? Palette.Warn : Palette.Bess;
                MatUtil.SetLamp(socFillRenderer, c, 1.6f);
            }

            if (ledStrips != null)
            {
                for (int i = 0; i < ledStrips.Length; i++)
                {
                    if (ledStrips[i] == null) continue;
                    Color c; float k;
                    float phase = Mathf.Repeat(Time.unscaledTime * 1.5f - i * 0.25f, 1f);
                    switch (b.state)
                    {
                        case "Charging": c = Palette.Bess; k = 0.8f + 2.2f * phase; break;
                        case "Discharging": c = Palette.Info; k = 0.8f + 2.2f * (1f - phase); break;
                        case "Tripped": c = Palette.Crit; k = 3f * MatUtil.Blink(2.5f); break;
                        default: c = Palette.Off; k = 0.6f; break;
                    }
                    MatUtil.SetLamp(ledStrips[i], c, k);
                }
            }

            if (containers != null)
            {
                float heat = Mathf.Clamp01((b.cellTemp - 40f) / 15f);
                foreach (var r in containers)
                    if (r != null) MatUtil.SetEmission(r, new Color(1f, 0.3f, 0.05f), heat * (0.6f + 0.6f * Mathf.Sin(Time.unscaledTime * 5f)));
            }

            if (hvacFans != null)
            {
                float f = 0.4f + Mathf.Clamp01((b.cellTemp - 22f) / 15f) * 1.6f;
                foreach (var s in hvacFans) if (s != null) s.speedFactor = f;
            }
        }
    }
}
