using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

// ============================================================================
//  What-If engine: clones the live plant state and fast-forwards the twin
//  (same physics + EMS + protection) to answer questions such as
//  "What happens if a new factory adds +40 % load at night?"
// ============================================================================
namespace HybridPlant
{
    [Serializable]
    public class WhatIfParams
    {
        public float extraLoadPct = 40f;
        public float startHour = 18f;
        public float endHour = 6f;
        public string weather = "Current"; // Current | Clear | Cloudy | Storm
        public float horizonHours = 24f;
        public bool emsAuto = true;
    }

    public class WhatIfSample
    {
        public float hoursFromNow;
        public float load, renewable, generator, battery, soc, transformerPct, oilTemp, frequency;
    }

    public class WhatIfResult
    {
        public WhatIfParams parameters;
        public readonly List<WhatIfSample> samples = new List<WhatIfSample>();
        public readonly List<PlantEvent> events = new List<PlantEvent>();
        public float minSoc = 100f, maxTransformerPct, maxOilTemp, minFrequency = 50f, peakLoad;
        public float unservedKWh, fuelL, generatorHours, renewableKWh, generatorKWh, loadKWh;
        public int shedEvents;
        public string transformerTripAt, firstShedAt, generatorFirstStartAt, batteryEmptyAt;
        public bool Holds => transformerTripAt == null && firstShedAt == null && unservedKWh < 1f;
        public float RenewableShare => (renewableKWh + generatorKWh) > 0.1f ? renewableKWh / (renewableKWh + generatorKWh) * 100f : 0f;
    }

    public static class WhatIfEngine
    {
        public const float Dt = 10f;          // s per forecast step
        public const float SampleEvery = 900f; // 15 min

        public static WhatIfResult Run(PlantSnapshot live, WhatIfParams p, bool applyExtraLoad)
        {
            var m = new PlantModel(PlantModel.CloneSnapshot(live));
            if (!string.IsNullOrEmpty(p.weather) && p.weather != "Current") m.S.weather = p.weather;
            m.S.loads.extraLoadPct = applyExtraLoad ? p.extraLoadPct : 0f;
            m.S.loads.extraStartHour = p.startHour;
            m.S.loads.extraEndHour = p.endHour;
            m.S.emsAutoLoadManagement = p.emsAuto;
            m.Events.Clear();

            var r = new WhatIfResult { parameters = p };
            float total = p.horizonHours * 3600f;
            float elapsed = 0f, sampleAcc = SampleEvery;
            float dtH = Dt / 3600f;

            while (elapsed < total)
            {
                m.Step(Dt);
                elapsed += Dt;
                sampleAcc += Dt;
                var s = m.S;

                r.minSoc = Mathf.Min(r.minSoc, s.battery.soc);
                if (s.substation.transformerOnline) r.maxTransformerPct = Mathf.Max(r.maxTransformerPct, s.substation.loadPercent);
                r.maxOilTemp = Mathf.Max(r.maxOilTemp, s.substation.oilTemp);
                r.minFrequency = Mathf.Min(r.minFrequency, s.substation.frequency);
                r.peakLoad = Mathf.Max(r.peakLoad, s.loads.totalDemand);
                r.unservedKWh += s.loads.unserved * dtH;
                r.fuelL += s.generator.fuelRateLph * dtH;
                if (s.generator.state == "Running") r.generatorHours += dtH;
                r.renewableKWh += (s.flow.pvToBus + s.flow.windToBus) * dtH;
                r.generatorKWh += s.flow.genToBus * dtH;
                r.loadKWh += s.loads.totalServed * dtH;
                // load that is shed counts as unserved energy
                foreach (var f in s.loads.feeders) if (!f.energized) r.unservedKWh += f.demand * dtH;
                if (r.batteryEmptyAt == null && s.battery.soc <= 10.5f) r.batteryEmptyAt = Clock(s);

                foreach (var e in m.Events)
                {
                    r.events.Add(e);
                    if (e.message.Contains("LOAD SHEDDING")) { r.shedEvents++; if (r.firstShedAt == null) r.firstShedAt = e.TimeText(); }
                    if (e.message.Contains("CB-TR TRIPPED") && r.transformerTripAt == null) r.transformerTripAt = e.TimeText();
                    if (e.message.Contains("AUTO-START") && r.generatorFirstStartAt == null) r.generatorFirstStartAt = e.TimeText();
                }
                m.Events.Clear();

                if (sampleAcc >= SampleEvery)
                {
                    sampleAcc = 0f;
                    r.samples.Add(new WhatIfSample
                    {
                        hoursFromNow = elapsed / 3600f,
                        load = s.loads.totalDemand,
                        renewable = s.flow.pvToBus + s.flow.windToBus,
                        generator = s.flow.genToBus,
                        battery = s.flow.bessToBus,
                        soc = s.battery.soc,
                        transformerPct = s.substation.loadPercent,
                        oilTemp = s.substation.oilTemp,
                        frequency = s.substation.frequency,
                    });
                }
            }
            return r;
        }

        static string Clock(PlantSnapshot s)
        {
            int h = (int)s.timeOfDay;
            int mm = (int)((s.timeOfDay - h) * 60f);
            return $"D{s.day} {h:00}:{mm:00}";
        }

        /// <summary>Human readable verdict (uGUI rich text).</summary>
        public static string Report(WhatIfResult baseline, WhatIfResult scenario)
        {
            var p = scenario.parameters;
            var sb = new StringBuilder();
            sb.AppendLine($"<b>Scenario:</b> +{p.extraLoadPct:0}% load {p.startHour:00}:00-{p.endHour:00}:00, weather {p.weather}, next {p.horizonHours:0} h");
            if (scenario.transformerTripAt != null)
                sb.AppendLine($"<color=#FF5050><b>[FAIL] Main transformer TRIPS at {scenario.transformerTripAt}</b></color>");
            else if (scenario.firstShedAt != null)
                sb.AppendLine($"<color=#FFB020><b>[RISK] Plant survives only with LOAD SHEDDING (first at {scenario.firstShedAt})</b></color>");
            else if (scenario.maxTransformerPct > 100f)
                sb.AppendLine($"<color=#FFB020><b>[RISK] Transformer overloaded (max {scenario.maxTransformerPct:0}%) - accelerated aging</b></color>");
            else
                sb.AppendLine("<color=#50E080><b>[OK] Plant can supply the new load</b></color>");

            sb.AppendLine($"Peak demand: {baseline.peakLoad:0} -> <b>{scenario.peakLoad:0} kW</b>");
            sb.AppendLine($"Transformer max: {baseline.maxTransformerPct:0}% -> <b>{scenario.maxTransformerPct:0}%</b>   oil max {scenario.maxOilTemp:0} C");
            sb.AppendLine($"Battery min SoC: {baseline.minSoc:0}% -> <b>{scenario.minSoc:0}%</b>{(scenario.batteryEmptyAt != null ? $"  (empty at {scenario.batteryEmptyAt})" : "")}");
            sb.AppendLine($"Generator: {baseline.generatorHours:0.0} h -> <b>{scenario.generatorHours:0.0} h</b>, fuel {baseline.fuelL:0} -> <b>{scenario.fuelL:0} L</b>");
            sb.AppendLine($"Renewable share: {baseline.RenewableShare:0}% -> <b>{scenario.RenewableShare:0}%</b>");
            sb.AppendLine($"Unserved energy: {baseline.unservedKWh:0} -> <b>{scenario.unservedKWh:0} kWh</b>   min f {scenario.minFrequency:0.00} Hz");
            if (scenario.generatorFirstStartAt != null) sb.AppendLine($"Generator first auto-start: {scenario.generatorFirstStartAt}");
            return sb.ToString();
        }
    }
}
