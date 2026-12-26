using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace HybridPlant.UI
{
    /// <summary>Lightweight multi-series line chart drawn directly into the UI mesh.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public class UILineChart : MaskableGraphic
    {
        public class Series
        {
            public string name;
            public Color color;
            public float width = 2f;
            public float[] data = new float[0];
            public int count;
        }

        public readonly List<Series> series = new List<Series>();
        public float yMin = 0f, yMax = 100f;
        public bool autoScale = true;
        public bool includeZero = true;
        public int gridLines = 4;
        public Color gridColor = new Color(1f, 1f, 1f, 0.07f);
        public Color zeroColor = new Color(1f, 1f, 1f, 0.25f);
        public float[] markers; // optional horizontal reference lines (e.g. 100 %)
        public Color markerColor = new Color(1f, 0.3f, 0.3f, 0.6f);

        public Series AddSeries(string name, Color c, float width = 2f)
        {
            var s = new Series { name = name, color = c, width = width };
            series.Add(s);
            return s;
        }

        public void SetData(Series s, float[] values, int count)
        {
            if (s.data.Length < count) s.data = new float[Mathf.Max(count, 8)];
            System.Array.Copy(values, s.data, count);
            s.count = count;
        }

        public void Refresh()
        {
            if (autoScale)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                foreach (var s in series)
                    for (int i = 0; i < s.count; i++) { lo = Mathf.Min(lo, s.data[i]); hi = Mathf.Max(hi, s.data[i]); }
                if (lo == float.MaxValue) { lo = 0f; hi = 1f; }
                if (includeZero) { lo = Mathf.Min(lo, 0f); hi = Mathf.Max(hi, 0f); }
                if (markers != null) foreach (var m in markers) hi = Mathf.Max(hi, m);
                float pad = (hi - lo) * 0.08f + 1f;
                yMin = lo < 0f ? lo - pad : lo;
                yMax = hi + pad;
            }
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            var r = rectTransform.rect;
            for (int g = 0; g <= gridLines; g++)
            {
                float y = r.yMin + r.height * g / gridLines;
                Line(vh, new Vector2(r.xMin, y), new Vector2(r.xMax, y), 1f, gridColor);
            }
            if (yMin < 0f && yMax > 0f)
            {
                float y0 = Mathf.Lerp(r.yMin, r.yMax, Mathf.InverseLerp(yMin, yMax, 0f));
                Line(vh, new Vector2(r.xMin, y0), new Vector2(r.xMax, y0), 1f, zeroColor);
            }
            if (markers != null)
                foreach (var m in markers)
                {
                    float ym = Mathf.Lerp(r.yMin, r.yMax, Mathf.InverseLerp(yMin, yMax, m));
                    for (float x = r.xMin; x < r.xMax; x += 10f) Line(vh, new Vector2(x, ym), new Vector2(Mathf.Min(x + 5f, r.xMax), ym), 1.5f, markerColor);
                }

            foreach (var s in series)
            {
                if (s.count < 2) continue;
                Vector2 prev = Map(r, 0, s.count, s.data[0]);
                for (int i = 1; i < s.count; i++)
                {
                    Vector2 p = Map(r, i, s.count, s.data[i]);
                    Line(vh, prev, p, s.width, s.color);
                    prev = p;
                }
            }
        }

        Vector2 Map(Rect r, int i, int n, float v)
        {
            float x = r.xMin + r.width * i / (n - 1f);
            float y = r.yMin + r.height * Mathf.Clamp01(Mathf.InverseLerp(yMin, yMax, v));
            return new Vector2(x, y);
        }

        static void Line(VertexHelper vh, Vector2 a, Vector2 b, float w, Color c)
        {
            Vector2 d = b - a;
            if (d.sqrMagnitude < 1e-6f) return;
            d.Normalize();
            Vector2 n = new Vector2(-d.y, d.x) * (w * 0.5f);
            int idx = vh.currentVertCount;
            UIVertex v = UIVertex.simpleVert;
            v.color = c;
            v.position = a - n; vh.AddVert(v);
            v.position = a + n; vh.AddVert(v);
            v.position = b + n; vh.AddVert(v);
            v.position = b - n; vh.AddVert(v);
            vh.AddTriangle(idx, idx + 1, idx + 2);
            vh.AddTriangle(idx + 2, idx + 3, idx);
        }
    }
}
