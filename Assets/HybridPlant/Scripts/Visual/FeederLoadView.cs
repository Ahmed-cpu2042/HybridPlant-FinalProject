using UnityEngine;

namespace HybridPlant
{
    /// <summary>Load area (houses / factory / hospital): windows light up when the feeder is
    /// energized, go dark on load shedding or blackout; red warning beacon when shed.</summary>
    public class FeederLoadView : MonoBehaviour
    {
        public string feederId;
        public Renderer[] windows;
        public Renderer shedBeacon;
        public Light[] streetLights;

        static readonly Color Warm = new Color(1f, 0.78f, 0.45f);

        void Update()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null) return;
            var s = pc.State;
            var f = s.Feeder(feederId);
            if (f == null) return;

            float t = s.timeOfDay;
            float night = 1f - Mathf.Clamp01(Mathf.Min(Mathf.InverseLerp(5.5f, 7.5f, t), Mathf.InverseLerp(19f, 17.5f, t)));
            bool on = f.energized;
            float brightness = on ? Mathf.Lerp(0.15f, 2.2f, night) * Mathf.Clamp01(f.demand > 0 ? f.served / f.demand : 0f) : 0f;
            if (windows != null)
                for (int i = 0; i < windows.Length; i++)
                    if (windows[i] != null)
                    {
                        float flick = 0.85f + 0.15f * Mathf.PerlinNoise(i * 3.1f, Time.unscaledTime * 0.2f);
                        MatUtil.SetLamp(windows[i], Warm, brightness * flick);
                    }

            if (shedBeacon != null)
            {
                if (f.shed || !f.energized) MatUtil.SetLamp(shedBeacon, Palette.Crit, 3f * MatUtil.Blink(1.5f));
                else MatUtil.SetLamp(shedBeacon, Palette.Ok, 0.8f);
            }

            if (streetLights != null)
                foreach (var l in streetLights) if (l != null) l.enabled = on && night > 0.5f;
        }
    }
}
