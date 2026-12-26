using UnityEngine;

namespace HybridPlant
{
    /// <summary>Diesel/gas genset twin: beacon, exhaust smoke, engine shake, fuel gauge, hot stack.</summary>
    public class GeneratorView : MonoBehaviour
    {
        public Renderer beacon;
        public ParticleSystem smoke;
        public Transform body;
        public Transform fuelGaugeFill;   // scaled on Y (pivot at bottom)
        public Renderer fuelGaugeRenderer;
        public Renderer stackTip;
        public Spinner radiatorFan;

        Vector3 _bodyBase;

        void Start()
        {
            if (body != null) _bodyBase = body.localPosition;
        }

        void Update()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null) return;
            var g = pc.State.generator;
            float load = g.ratedKW > 0f ? g.power / g.ratedKW : 0f;

            Color c; float k;
            switch (g.state)
            {
                case "Running": c = Palette.Ok; k = 2.2f; break;
                case "Starting": c = Palette.Warn; k = 3f * MatUtil.Blink(3f); break;
                case "Cooldown": c = Palette.Info; k = 1.5f; break;
                case "Fault": c = Palette.Crit; k = 3f * MatUtil.Blink(2.5f); break;
                default: c = Palette.Off; k = 0.5f; break;
            }
            if (beacon != null) MatUtil.SetLamp(beacon, c, k);

            if (smoke != null)
            {
                var em = smoke.emission;
                float rate = g.state == "Running" ? 6f + 30f * load : g.state == "Starting" ? 45f : g.state == "Cooldown" ? 3f : 0f;
                em.rateOverTime = rate;
                var main = smoke.main;
                main.startColor = g.state == "Starting" ? new Color(0.12f, 0.12f, 0.12f, 0.8f) : new Color(0.55f, 0.55f, 0.58f, 0.45f);
            }

            bool running = g.state == "Running" || g.state == "Starting";
            if (body != null)
                body.localPosition = _bodyBase + (running ? Random.insideUnitSphere * (0.015f + 0.02f * load) : Vector3.zero);

            if (fuelGaugeFill != null)
            {
                var s = fuelGaugeFill.localScale;
                s.y = Mathf.Max(0.001f, g.fuelLevel / 100f);
                fuelGaugeFill.localScale = s;
            }
            if (fuelGaugeRenderer != null)
                MatUtil.SetLamp(fuelGaugeRenderer, g.fuelLevel < 20f ? Palette.Crit : g.fuelLevel < 40f ? Palette.Warn : Palette.Ok, 1.2f);

            if (stackTip != null)
            {
                float hot = Mathf.Clamp01((g.exhaustTemp - 250f) / 300f);
                MatUtil.SetEmission(stackTip, new Color(1f, 0.35f, 0.05f), hot * 3f);
            }
            if (radiatorFan != null) radiatorFan.speedFactor = running ? 1f : 0f;
        }
    }
}
