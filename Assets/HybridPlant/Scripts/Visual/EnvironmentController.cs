using UnityEngine;
using UnityEngine.Rendering;

namespace HybridPlant
{
    /// <summary>Day/night cycle and weather visuals driven by the SCADA clock & weather.</summary>
    public class EnvironmentController : MonoBehaviour
    {
        public Light sun;
        public Light moon;
        public Transform cloudLayer;
        public Renderer[] cloudRenderers;
        public ParticleSystem rain;

        Material _sky;
        float _cloudAlpha;
        float _lightning;
        static readonly int Exposure = Shader.PropertyToID("_Exposure");
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

        void Start()
        {
            if (RenderSettings.skybox != null)
            {
                _sky = new Material(RenderSettings.skybox);
                RenderSettings.skybox = _sky;
            }
            if (sun != null) RenderSettings.sun = sun;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
        }

        void Update()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null) return;
            var s = pc.State;
            float t = s.timeOfDay;
            float dt = Time.unscaledDeltaTime;

            float theta = (t - 6f) / 12f * Mathf.PI;
            Vector3 sunDir = new Vector3(Mathf.Cos(theta), Mathf.Sin(theta) * 0.85f, -Mathf.Abs(Mathf.Sin(theta)) * 0.45f - 0.15f).normalized;
            float elev = sunDir.y;
            float day = Mathf.Clamp01(elev * 3.5f + 0.1f);

            float weatherDim = s.weather == "Storm" ? 0.3f : s.weather == "Cloudy" ? 0.55f : 1f;

            if (sun != null)
            {
                sun.transform.rotation = Quaternion.LookRotation(-sunDir);
                Color warm = new Color(1f, 0.55f, 0.3f);
                sun.color = Color.Lerp(warm, new Color(1f, 0.96f, 0.9f), Mathf.Clamp01(elev * 2.5f));
                sun.intensity = Mathf.Clamp01(elev * 4f) * 1.6f * weatherDim;
                sun.shadows = elev > 0.02f ? LightShadows.Soft : LightShadows.None;
            }
            if (moon != null)
            {
                moon.transform.rotation = Quaternion.LookRotation(new Vector3(-sunDir.x, -Mathf.Abs(sunDir.y) - 0.4f, 0.3f).normalized);
                moon.intensity = (1f - day) * 0.35f * (0.5f + 0.5f * weatherDim);
            }

            // lightning flashes in storm
            if (s.weather == "Storm" && Random.value < dt * 0.25f) _lightning = 1f;
            _lightning = Mathf.MoveTowards(_lightning, 0f, dt * 4f);

            Color skyDay = new Color(0.52f, 0.64f, 0.82f), skyNight = new Color(0.05f, 0.07f, 0.13f);
            Color eqDay = new Color(0.45f, 0.48f, 0.5f), eqNight = new Color(0.04f, 0.05f, 0.08f);
            Color grDay = new Color(0.25f, 0.24f, 0.2f), grNight = new Color(0.02f, 0.02f, 0.03f);
            float amb = day * Mathf.Lerp(0.6f, 1f, weatherDim);
            RenderSettings.ambientSkyColor = Color.Lerp(skyNight, skyDay, amb) + Color.white * _lightning * 0.8f;
            RenderSettings.ambientEquatorColor = Color.Lerp(eqNight, eqDay, amb);
            RenderSettings.ambientGroundColor = Color.Lerp(grNight, grDay, amb);

            Color fogDay = s.weather == "Clear" ? new Color(0.68f, 0.76f, 0.86f) : new Color(0.55f, 0.58f, 0.62f);
            RenderSettings.fogColor = Color.Lerp(new Color(0.03f, 0.04f, 0.07f), fogDay, amb);
            float fogTarget = s.weather == "Storm" ? 0.0065f : s.weather == "Cloudy" ? 0.0028f : 0.0011f;
            RenderSettings.fogDensity = Mathf.Lerp(RenderSettings.fogDensity, fogTarget, 1f - Mathf.Exp(-dt * 1.5f));

            if (_sky != null && _sky.HasProperty(Exposure))
                _sky.SetFloat(Exposure, Mathf.Lerp(0.08f, 1.25f, day) * Mathf.Lerp(0.55f, 1f, weatherDim) + _lightning * 2f);

            // clouds
            float cloudTarget = s.weather == "Clear" ? 0f : 1f;
            _cloudAlpha = Mathf.MoveTowards(_cloudAlpha, cloudTarget, dt * 0.5f);
            if (cloudLayer != null)
            {
                cloudLayer.gameObject.SetActive(_cloudAlpha > 0.01f);
                float dirRad = s.wind.windDir * Mathf.Deg2Rad;
                Vector3 drift = -new Vector3(Mathf.Sin(dirRad), 0f, Mathf.Cos(dirRad)) * s.wind.windSpeed * 0.6f * dt;
                foreach (Transform c in cloudLayer)
                {
                    c.position += drift;
                    if (c.position.x > 400f) c.position -= new Vector3(800f, 0f, 0f);
                    if (c.position.x < -400f) c.position += new Vector3(800f, 0f, 0f);
                    if (c.position.z > 400f) c.position -= new Vector3(0f, 0f, 800f);
                    if (c.position.z < -400f) c.position += new Vector3(0f, 0f, 800f);
                }
                cloudLayer.localScale = new Vector3(1f, Mathf.Lerp(0.2f, 1f, _cloudAlpha), 1f);
            }
            if (cloudRenderers != null)
            {
                Color cc = s.weather == "Storm" ? new Color(0.33f, 0.35f, 0.38f) : new Color(0.85f, 0.87f, 0.9f);
                cc *= Mathf.Lerp(0.15f, 1f, day);
                cc.a = 1f;
                foreach (var r in cloudRenderers) if (r != null) MatUtil.SetBase(r, cc);
            }

            if (rain != null)
            {
                var em = rain.emission;
                em.rateOverTime = s.weather == "Storm" ? 2500f : 0f;
            }
        }
    }
}
