using UnityEngine;

namespace HybridPlant
{
    /// <summary>
    /// Turns a Light on at night and off during the day, following the SCADA clock
    /// (PlantController.State.timeOfDay). Attach to any GameObject that has a Light
    /// (or a Light in its children). The fade happens smoothly around dusk/dawn.
    /// </summary>
    public class NightLight : MonoBehaviour
    {
        [Header("Timing (hours on the SCADA clock)")]
        [Range(0f, 24f)] public float duskStart = 17.5f;
        [Range(0f, 24f)] public float duskEnd = 19f;
        [Range(0f, 24f)] public float dawnStart = 5.5f;
        [Range(0f, 24f)] public float dawnEnd = 7.5f;

        [Header("Light")]
        [Tooltip("Intensity at full night. 0 = keep the Light's own intensity.")]
        public float nightIntensity = 0f;
        [Tooltip("How fast the lamp fades in/out.")]
        public float fadeSpeed = 4f;

        [Header("Optional")]
        [Tooltip("Bulb / glass renderer that glows while the lamp is on.")]
        public Renderer glowRenderer;
        [Tooltip("Colour of the glow. Warm white by default.")]
        public Color glowColor = new Color(1f, 0.78f, 0.45f);

        Light _light;
        float _maxIntensity;
        float _current;

        void Awake()
        {
            _light = GetComponent<Light>();
            if (_light == null) _light = GetComponentInChildren<Light>(true);
            if (_light == null)
            {
                Debug.LogWarning($"[NightLight] No Light found on '{name}'.", this);
                enabled = false;
                return;
            }
            _maxIntensity = nightIntensity > 0f ? nightIntensity : _light.intensity;
            if (_maxIntensity <= 0f) _maxIntensity = 1f;
            Apply(0f);
        }

        void Update()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null) return;

            float t = pc.State.timeOfDay;
            float dusk = Mathf.InverseLerp(duskStart, duskEnd, t);
            float dawn = 1f - Mathf.InverseLerp(dawnStart, dawnEnd, t);
            float night = Mathf.Clamp01(Mathf.Max(dusk, dawn));

            _current = Mathf.MoveTowards(_current, night, fadeSpeed * Time.unscaledDeltaTime);
            Apply(_current);
        }

        void Apply(float night)
        {
            if (_light == null) return;
            _light.intensity = _maxIntensity * night;
            _light.enabled = night > 0.005f;
            if (glowRenderer != null) MatUtil.SetLamp(glowRenderer, glowColor, 2.5f * night);
        }
    }
}
