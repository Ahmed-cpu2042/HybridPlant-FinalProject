using UnityEngine;

namespace HybridPlant
{
    public enum FlowChannel { PV, Wind, Generator, Bess, BusToTransformer, F1, F2, F3, WT1, WT2, WT3 }

    /// <summary>
    /// Glowing cable with moving energy pulses. Pulse speed, size and line width follow
    /// the live power (kW) of the channel; direction follows the sign (BESS charge/discharge).
    /// </summary>
    public class EnergyFlowLine : MonoBehaviour
    {
        public FlowChannel channel;
        public Vector3[] points;
        public Color color = Color.cyan;
        public float maxKW = 800f;
        public int pulseCount = 10;
        public float pulseSize = 1.1f;
        public Material lineMaterial;   // URP Unlit
        public Material pulseMaterial;  // URP Unlit (HDR color -> bloom)

        LineRenderer _lr;
        Transform[] _pulses;
        Renderer[] _pulseRenderers;
        float[] _cum;
        float _length;
        float _offset;
        Material _lineMat, _pulseMat;
        float _smoothedKW;

        static readonly int BaseColor = Shader.PropertyToID("_BaseColor");

        void Start()
        {
            if (points == null || points.Length < 2) { enabled = false; return; }
            _cum = new float[points.Length];
            for (int i = 1; i < points.Length; i++) _cum[i] = _cum[i - 1] + Vector3.Distance(points[i - 1], points[i]);
            _length = Mathf.Max(0.01f, _cum[points.Length - 1]);

            _lr = gameObject.GetComponent<LineRenderer>();
            if (_lr == null) _lr = gameObject.AddComponent<LineRenderer>();
            _lr.positionCount = points.Length;
            _lr.SetPositions(points);
            _lr.useWorldSpace = true;
            _lr.numCornerVertices = 2;
            _lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _lr.receiveShadows = false;
            if (lineMaterial != null) { _lineMat = new Material(lineMaterial); _lr.sharedMaterial = _lineMat; }

            if (pulseMaterial != null) _pulseMat = new Material(pulseMaterial);
            _pulses = new Transform[pulseCount];
            _pulseRenderers = new Renderer[pulseCount];
            for (int i = 0; i < pulseCount; i++)
            {
                var p = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Destroy(p.GetComponent<Collider>());
                p.name = "Pulse";
                p.transform.SetParent(transform, false);
                var r = p.GetComponent<Renderer>();
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                if (_pulseMat != null) r.sharedMaterial = _pulseMat;
                _pulses[i] = p.transform;
                _pulseRenderers[i] = r;
            }
        }

        float ReadKW(PlantSnapshot s)
        {
            var f = s.flow;
            switch (channel)
            {
                case FlowChannel.PV: return f.pvToBus;
                case FlowChannel.Wind: return f.windToBus;
                case FlowChannel.Generator: return f.genToBus;
                case FlowChannel.Bess: return f.bessToBus;
                case FlowChannel.BusToTransformer: return f.busToTransformer;
                case FlowChannel.F1: return f.f1;
                case FlowChannel.F2: return f.f2;
                case FlowChannel.F3: return f.f3;
                case FlowChannel.WT1: return Turbine(s, 0);
                case FlowChannel.WT2: return Turbine(s, 1);
                case FlowChannel.WT3: return Turbine(s, 2);
            }
            return 0f;
        }

        static float Turbine(PlantSnapshot s, int i) =>
            s.wind?.turbines != null && i < s.wind.turbines.Length ? s.wind.turbines[i].power : 0f;

        Vector3 PointAt(float d)
        {
            for (int i = 1; i < points.Length; i++)
            {
                if (d <= _cum[i])
                {
                    float seg = _cum[i] - _cum[i - 1];
                    float t = seg > 0.0001f ? (d - _cum[i - 1]) / seg : 0f;
                    return Vector3.Lerp(points[i - 1], points[i], t);
                }
            }
            return points[points.Length - 1];
        }

        void Update()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null || _pulses == null) return;
            float kw = ReadKW(pc.State);
            _smoothedKW = Mathf.Lerp(_smoothedKW, kw, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 4f));
            float a = Mathf.Abs(_smoothedKW);
            float frac = Mathf.Clamp01(a / maxKW);
            bool active = a > 1f;
            float dir = _smoothedKW >= 0f ? 1f : -1f;

            float speed = 6f + 34f * frac;
            _offset += speed * Time.unscaledDeltaTime * dir;

            // never scale to zero (degenerate normals -> NaN pixels that bloom smears); hide the renderer instead
            float size = pulseSize * (0.45f + 0.9f * Mathf.Sqrt(frac));
            for (int i = 0; i < _pulses.Length; i++)
            {
                if (_pulseRenderers[i].enabled != active) _pulseRenderers[i].enabled = active;
                if (!active) continue;
                float d = Mathf.Repeat(_offset + i * _length / _pulses.Length, _length);
                _pulses[i].position = PointAt(d) + Vector3.up * 0.05f;
                _pulses[i].localScale = Vector3.one * size;
            }

            if (_pulseMat != null) _pulseMat.SetColor(BaseColor, color * (2.2f + 3f * frac));
            if (_lineMat != null)
            {
                Color lc = active ? Color.Lerp(color * 0.35f, color * 1.6f, frac) : new Color(0.16f, 0.17f, 0.19f);
                _lineMat.SetColor(BaseColor, lc);
            }
            float w = active ? 0.16f + 0.5f * frac : 0.12f;
            _lr.startWidth = w;
            _lr.endWidth = w;
        }

        void OnDrawGizmos()
        {
            if (points == null) return;
            Gizmos.color = color;
            for (int i = 1; i < points.Length; i++) Gizmos.DrawLine(points[i - 1], points[i]);
        }
    }
}
