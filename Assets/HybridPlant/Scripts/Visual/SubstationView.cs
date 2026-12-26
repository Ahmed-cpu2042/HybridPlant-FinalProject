using UnityEngine;

namespace HybridPlant
{
    /// <summary>Substation twin: transformer heat glow, cooling fans, energized busbar.</summary>
    public class SubstationView : MonoBehaviour
    {
        public Renderer transformerBody;
        public Spinner[] coolingFans;
        public Renderer[] busbars;
        public Renderer[] feederBusbars;

        void Update()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null) return;
            var s = pc.State;
            var sub = s.substation;

            if (transformerBody != null)
            {
                float heat = Mathf.Clamp01((sub.oilTemp - 70f) / 35f);
                Color c = Color.Lerp(new Color(1f, 0.55f, 0.1f), new Color(1f, 0.1f, 0.05f), heat);
                float k = heat * (sub.oilTemp > 95f ? 1.2f + 0.8f * Mathf.Sin(Time.unscaledTime * 6f) : 1f);
                MatUtil.SetEmission(transformerBody, c, Mathf.Max(0f, k) * 1.5f);
            }

            bool cooling = !s.HasFault(PlantIds.FAULT_TR_COOLING) && sub.transformerOnline;
            float fan = cooling ? 0.5f + Mathf.Clamp01(sub.loadPercent / 100f) : 0f;
            if (coolingFans != null) foreach (var f in coolingFans) if (f != null) f.speedFactor = fan;

            bool busLive = s.flow.pvToBus + s.flow.windToBus + s.flow.genToBus + Mathf.Abs(s.flow.bessToBus) > 1f;
            if (busbars != null)
                foreach (var b in busbars) if (b != null) MatUtil.SetLamp(b, busLive ? Palette.Grid : Palette.Off, busLive ? 1.4f : 0.1f);
            bool lvLive = sub.transformerOnline && busLive;
            if (feederBusbars != null)
                foreach (var b in feederBusbars) if (b != null) MatUtil.SetLamp(b, lvLive ? Palette.Load : Palette.Off, lvLive ? 1.0f : 0.1f);
        }
    }
}
