using System.Collections.Generic;
using UnityEngine;

namespace HybridPlant
{
    public static class Palette
    {
        public static readonly Color Ok = new Color(0.30f, 0.92f, 0.50f);
        public static readonly Color Warn = new Color(1.00f, 0.72f, 0.18f);
        public static readonly Color Crit = new Color(1.00f, 0.28f, 0.28f);
        public static readonly Color Off = new Color(0.45f, 0.48f, 0.52f);
        public static readonly Color Info = new Color(0.35f, 0.75f, 1.00f);
        public static readonly Color Solar = new Color(1.00f, 0.82f, 0.20f);
        public static readonly Color Wind = new Color(0.30f, 0.85f, 1.00f);
        public static readonly Color Gen = new Color(1.00f, 0.50f, 0.15f);
        public static readonly Color Bess = new Color(0.35f, 1.00f, 0.55f);
        public static readonly Color Load = new Color(0.95f, 0.95f, 1.00f);
        public static readonly Color Grid = new Color(0.75f, 0.55f, 1.00f);

        public static Color ForStatus(int status)
        {
            switch (status)
            {
                case 0: return Ok;
                case 1: return Warn;
                case 2: return Crit;
                default: return Off;
            }
        }

        public static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);
    }

    /// <summary>Caches a per-renderer material instance and drives URP Lit base/emission colors.</summary>
    public static class MatUtil
    {
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");
        static readonly Dictionary<Renderer, Material> Cache = new Dictionary<Renderer, Material>();

        public static Material Instance(Renderer r)
        {
            if (r == null) return null;
            var id = r;
            if (!Cache.TryGetValue(id, out var m) || m == null)
            {
                m = r.material; // instantiates
                m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
                Cache[id] = m;
            }
            return m;
        }

        public static void SetEmission(Renderer r, Color c, float intensity)
        {
            var m = Instance(r);
            if (m != null) m.SetColor(EmissionColor, c * intensity);
        }

        public static void SetBase(Renderer r, Color c)
        {
            var m = Instance(r);
            if (m != null) m.SetColor(BaseColor, c);
        }

        public static void SetLamp(Renderer r, Color c, float intensity)
        {
            var m = Instance(r);
            if (m == null) return;
            m.SetColor(BaseColor, Color.Lerp(c * 0.25f, c, Mathf.Clamp01(intensity)));
            m.SetColor(EmissionColor, c * intensity);
        }

        public static float Blink(float hz = 2f) => (Mathf.Sin(Time.unscaledTime * hz * Mathf.PI * 2f) > 0f) ? 1f : 0.1f;
    }

    /// <summary>Formats the live SCADA values of a unit for labels and HUD cards.</summary>
    public static class PlantText
    {
        public static int Status(string key, PlantSnapshot s)
        {
            if (s == null) return -1;
            switch (key)
            {
                case PlantIds.SOLAR:
                    if (!s.solar.inverterOnline) return 2;
                    if (!s.IsClosed(PlantIds.CB_PV)) return 1;
                    return s.solar.acPower > 1f ? 0 : -1;
                case PlantIds.WIND:
                {
                    int worst = 0;
                    foreach (var t in s.wind.turbines) worst = Mathf.Max(worst, TurbineStatus(t));
                    if (!s.IsClosed(PlantIds.CB_WIND)) worst = Mathf.Max(worst, 1);
                    return worst;
                }
                case PlantIds.GEN:
                    switch (s.generator.state)
                    {
                        case "Fault": return 2;
                        case "Starting": return 1;
                        case "Running": return s.generator.fuelLevel < 20f ? 1 : 0;
                        default: return s.generator.fuelLevel < 20f ? 1 : -1;
                    }
                case PlantIds.BESS:
                    if (s.battery.bmsTrip || s.battery.cellTemp > 50f) return 2;
                    if (s.battery.cellTemp > 45f || s.battery.soc < 15f || !s.IsClosed(PlantIds.CB_BESS)) return 1;
                    return 0;
                case PlantIds.SUB:
                    if (!s.substation.transformerOnline || s.substation.oilTemp > 95f) return 2;
                    if (s.substation.oilTemp > 85f || s.substation.loadPercent > 100f || Mathf.Abs(s.substation.frequency - 50f) > 0.5f) return 1;
                    return 0;
                case PlantIds.F1:
                case PlantIds.F2:
                case PlantIds.F3:
                {
                    var f = s.Feeder(key);
                    if (f == null) return -1;
                    if (f.shed) return 2;
                    if (!f.energized) return 2;
                    return s.loads.unserved > 1f ? 1 : 0;
                }
            }
            if (key.StartsWith("WT-"))
            {
                foreach (var t in s.wind.turbines) if (t.id == key) return TurbineStatus(t);
            }
            return 0;
        }

        public static int TurbineStatus(TurbineData t)
        {
            if (t.state == "Tripped" || t.vibration > 7.1f) return 2;
            if (t.state == "CutOut" || t.vibration > 4.5f || t.failureProb > 0.6f) return 1;
            if (t.state == "Idle") return -1;
            return 0;
        }

        public static string Title(string key)
        {
            switch (key)
            {
                case PlantIds.SOLAR: return "SOLAR PV FARM";
                case PlantIds.WIND: return "WIND FARM";
                case PlantIds.GEN: return "BACKUP GENERATOR";
                case PlantIds.BESS: return "BATTERY STORAGE (BESS)";
                case PlantIds.SUB: return "SUBSTATION & MAIN BUSBAR";
                case PlantIds.F1: return "F1 RESIDENTIAL";
                case PlantIds.F2: return "F2 INDUSTRIAL";
                case PlantIds.F3: return "F3 HOSPITAL (CRITICAL)";
            }
            return key;
        }

        public static string Short(string key, PlantSnapshot s)
        {
            if (s == null) return "--";
            switch (key)
            {
                case PlantIds.SOLAR:
                    return $"{s.solar.acPower:0} kW  |  {s.solar.irradiance:0} W/m²\nPanel {s.solar.panelTemp:0}°C  |  η {s.solar.inverterEff:0.0}%";
                case PlantIds.WIND:
                    return $"{s.wind.totalPower:0} kW  |  wind {s.wind.windSpeed:0.0} m/s";
                case PlantIds.GEN:
                    return $"{s.generator.state.ToUpper()}  {s.generator.power:0} kW\nFuel {s.generator.fuelLevel:0}%  |  Exh {s.generator.exhaustTemp:0}°C";
                case PlantIds.BESS:
                    return $"SoC {s.battery.soc:0}%  |  {s.battery.state}\n{Mathf.Abs(s.battery.power):0} kW  |  {s.battery.cellTemp:0.0}°C";
                case PlantIds.SUB:
                    return $"Load {s.substation.loadPercent:0}%  |  {s.substation.frequency:0.00} Hz\nOil {s.substation.oilTemp:0}°C  |  {s.substation.busVoltageKV:0.00} kV";
                case PlantIds.F1:
                case PlantIds.F2:
                case PlantIds.F3:
                {
                    var f = s.Feeder(key);
                    if (f == null) return "--";
                    string st = f.shed ? "SHED" : f.energized ? "ENERGIZED" : "DE-ENERGIZED";
                    return $"{f.served:0} kW  |  {st}";
                }
            }
            if (key.StartsWith("WT-"))
            {
                foreach (var t in s.wind.turbines)
                    if (t.id == key)
                        return $"{t.state.ToUpper()}  {t.rpm:0.0} rpm  {t.power:0} kW\nVib {t.vibration:0.0} mm/s  |  Gen {t.genTemp:0}°C";
            }
            return "";
        }
    }
}
