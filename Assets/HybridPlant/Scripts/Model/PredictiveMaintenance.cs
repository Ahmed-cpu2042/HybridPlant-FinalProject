using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// ============================================================================
//  Predictive Maintenance (AI) for the wind turbine gearboxes.
//  Two-stage model, as used in wind-turbine condition monitoring:
//   1. Normal Behaviour Model (learned from healthy SCADA data)
//        expected vibration = a + b * rpm
//        expected temp rise = c + d * powerCurve(windSpeed)
//   2. Logistic regression on the deviations from normal:
//        P(gearbox reaches ISO 10816 zone D or trips within the horizon)
//        features = vibration excess (mm/s), 1-h trend of the excess (mm/s/h),
//                   temperature excess (C)
//   + Remaining Useful Life: degradation-path model - wear makes the vibration
//     excess grow ~quadratically, so sqrt(excess) is extrapolated linearly to
//     the trip limit (a straight line on the raw value would be optimistic).
//  Coefficients are trained by Tools/scada_simulator/train_pdm_model.py and
//  loaded from StreamingAssets/pdm_model.json (defaults below = last training).
// ============================================================================
namespace HybridPlant
{
    [Serializable]
    public class PdmModelParams
    {
        public float intercept = -2.367f;
        public float coef_vibration = 2.638f;   // per mm/s of vibration excess
        public float coef_trend = 6.051f;       // per mm/s/h
        public float coef_temp_rise = 0f;       // per C of temperature excess
        public float nbm_vib_intercept = 0.699f;
        public float nbm_vib_per_rpm = 0.0901f;
        public float nbm_temp_intercept = 13.09f;
        public float nbm_temp_per_pu = 42.55f;
        public float horizon_hours = 6f;
        public float accuracy = 0.921f;
        public float precision = 1f;
        public float recall = 0.557f;
        public int samples = 14316;
        public string trained_by = "built-in defaults (train_pdm_model.py, 60 episodes)";
    }

    public class PredictiveMaintenance
    {
        public PdmModelParams Model = new PdmModelParams();
        public const float SampleIntervalSim = 300f; // 5 min of sim time
        const int Window = 12;                       // 1 h of samples (tracks accelerating wear)
        const int MinTrendSamples = 6;               // 30 min before a trend is trusted (noise)

        class History
        {
            public readonly List<float> t = new List<float>();
            public readonly List<float> v = new List<float>(); // vibration excess over normal behaviour
            public readonly List<float> hi = new List<float>(); // health index = sqrt(excess)
            public float trend, hiTrend;
        }

        readonly Dictionary<string, History> _hist = new Dictionary<string, History>();
        double _lastSample = double.MinValue;

        public PredictiveMaintenance()
        {
            TryLoad();
        }

        public void TryLoad()
        {
            try
            {
                string path = Path.Combine(Application.streamingAssetsPath, "pdm_model.json");
                if (File.Exists(path))
                {
                    Model = JsonUtility.FromJson<PdmModelParams>(File.ReadAllText(path));
                    Debug.Log($"[PdM] Loaded trained model ({Model.trained_by}, accuracy {Model.accuracy * 100f:0.0}%, n={Model.samples})");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PdM] Could not load pdm_model.json: " + e.Message);
            }
        }

        public static float Sigmoid(float z) => 1f / (1f + Mathf.Exp(-z));

        public float ExpectedVibration(float rpm) => Model.nbm_vib_intercept + Model.nbm_vib_per_rpm * rpm;

        public float ExpectedTempRise(TurbineData tb) =>
            Model.nbm_temp_intercept + Model.nbm_temp_per_pu * (tb.state == "Running" ? PlantModel.WindPowerCurve(tb.windSpeed) : 0f);

        public float Probability(float vibExcess, float trend, float tempExcess)
        {
            float z = Model.intercept + Model.coef_vibration * vibExcess + Model.coef_trend * trend + Model.coef_temp_rise * tempExcess;
            return Sigmoid(z);
        }

        /// <summary>Updates failureProb / rulHours on every turbine of the snapshot.</summary>
        public void Update(PlantSnapshot s)
        {
            if (s?.wind?.turbines == null) return;
            bool sample = s.simSeconds - _lastSample >= SampleIntervalSim || s.simSeconds < _lastSample;
            if (sample) _lastSample = s.simSeconds;

            foreach (var tb in s.wind.turbines)
            {
                if (!_hist.TryGetValue(tb.id, out var h)) _hist[tb.id] = h = new History();
                float vibExcess = tb.vibration - ExpectedVibration(tb.rpm);

                if (sample && tb.rpm > 0.5f)
                {
                    // maintenance done (vibration back to normal after a big excess) -> new history
                    if (h.v.Count > 0 && h.v[h.v.Count - 1] > 3f && vibExcess < 1f)
                    {
                        h.t.Clear(); h.v.Clear(); h.hi.Clear(); h.trend = h.hiTrend = 0f;
                    }
                    h.t.Add((float)(s.simSeconds / 3600.0));
                    h.v.Add(vibExcess);
                    h.hi.Add(Mathf.Sqrt(Mathf.Max(0f, vibExcess)));
                    if (h.t.Count > Window) { h.t.RemoveAt(0); h.v.RemoveAt(0); h.hi.RemoveAt(0); }
                    h.trend = Slope(h.t, h.v);
                    h.hiTrend = Slope(h.t, h.hi);
                }

                if (tb.state == "Tripped" && tb.vibration > 7.1f)
                {
                    tb.failureProb = 1f;
                    tb.rulHours = 0f;
                    continue;
                }
                float trend = Mathf.Max(0f, h.trend);
                float tempExcess = tb.genTemp - s.ambientTemp - ExpectedTempRise(tb);
                if (tb.rpm > 0.5f || tb.failureProb < 0.01f)
                    tb.failureProb = Probability(vibExcess, trend, tempExcess);
                // RUL only when there is a real degradation trend (not sensor noise)
                float hiLimit = Mathf.Sqrt(Mathf.Max(0f, PlantModel.VibTrip - ExpectedVibration(tb.rpm)));
                tb.rulHours = trend > 0.15f && vibExcess > 0.5f && h.hiTrend > 0.02f
                    ? Mathf.Max(0f, (hiLimit - Mathf.Sqrt(vibExcess)) / h.hiTrend)
                    : -1f;
            }
        }

        static float Slope(List<float> x, List<float> y)
        {
            int n = x.Count;
            if (n < MinTrendSamples) return 0f;
            float mx = 0f, my = 0f;
            for (int i = 0; i < n; i++) { mx += x[i]; my += y[i]; }
            mx /= n; my /= n;
            float num = 0f, den = 0f;
            for (int i = 0; i < n; i++) { num += (x[i] - mx) * (y[i] - my); den += (x[i] - mx) * (x[i] - mx); }
            return den > 1e-6f ? num / den : 0f;
        }
    }
}
