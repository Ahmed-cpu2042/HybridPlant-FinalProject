using UnityEngine;

namespace HybridPlant
{
    /// <summary>Wind turbine twin: rotor speed = SCADA rpm, yaw = wind direction,
    /// blade pitch, status beacon, vibration shake and AI health glow.</summary>
    public class WindTurbineView : MonoBehaviour
    {
        public int turbineIndex;
        public Transform yawPivot;      // nacelle (rotates around Y)
        public Transform rotor;         // hub (rotates around local Z)
        public Transform[] bladePivots; // 3 blades (pitch around local Y)
        public Transform nacelleBody;   // shaken on high vibration
        public Renderer beacon;
        public Renderer nacelleRenderer;

        float _visualRpm;
        float _angle;
        float _yaw;
        Vector3 _nacelleBase;

        void Start()
        {
            if (nacelleBody != null) _nacelleBase = nacelleBody.localPosition;
            if (yawPivot != null) _yaw = yawPivot.eulerAngles.y;
        }

        void Update()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State?.wind?.turbines == null || turbineIndex >= pc.State.wind.turbines.Length) return;
            var tb = pc.State.wind.turbines[turbineIndex];
            float dt = Time.unscaledDeltaTime;

            // rotor: the twin shows the real rpm (independent of simulation speed)
            float tau = tb.state == "Tripped" ? 2.5f : 1.2f;
            _visualRpm = Mathf.Lerp(_visualRpm, tb.rpm, 1f - Mathf.Exp(-dt / tau));
            _angle = Mathf.Repeat(_angle + _visualRpm * 6f * dt, 360f);
            if (rotor != null) rotor.localRotation = Quaternion.Euler(0f, 0f, -_angle);

            // pitch
            if (bladePivots != null)
                for (int i = 0; i < bladePivots.Length; i++)
                    if (bladePivots[i] != null)
                        bladePivots[i].localRotation = Quaternion.Euler(0f, 0f, i * 120f) * Quaternion.Euler(0f, tb.pitch, 0f);

            // yaw into the wind (rotor faces where the wind comes from)
            if (yawPivot != null)
            {
                _yaw = Mathf.MoveTowardsAngle(_yaw, pc.State.wind.windDir, 4f * dt);
                yawPivot.rotation = Quaternion.Euler(0f, _yaw, 0f);
            }

            // vibration shake
            if (nacelleBody != null)
            {
                float amp = Mathf.Max(0f, tb.vibration - 3.5f) * 0.012f * Mathf.Clamp01(_visualRpm / 4f);
                nacelleBody.localPosition = _nacelleBase + (amp > 0f ? Random.insideUnitSphere * amp : Vector3.zero);
            }

            // status beacon
            Color c;
            float k = 1.5f;
            switch (tb.state)
            {
                case "Tripped": c = Palette.Crit; k = 3f * MatUtil.Blink(2.5f); break;
                case "CutOut": c = Palette.Warn; k = 2.5f * MatUtil.Blink(1f); break;
                case "Idle": c = Palette.Off; k = 0.6f; break;
                default: c = tb.vibration > 4.5f || tb.failureProb > 0.6f ? Palette.Warn : Palette.Ok; break;
            }
            if (beacon != null) MatUtil.SetLamp(beacon, c, k);

            // AI health glow on nacelle
            if (nacelleRenderer != null)
            {
                float risk = Mathf.Clamp01((tb.failureProb - 0.3f) / 0.7f);
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 4f);
                MatUtil.SetEmission(nacelleRenderer, Palette.Crit, risk * (0.4f + 1.4f * pulse));
            }
        }
    }
}
