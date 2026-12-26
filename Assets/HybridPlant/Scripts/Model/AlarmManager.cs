using System;
using System.Collections.Generic;

// ============================================================================
//  Alarm management: condition alarms (with hysteresis) evaluated on every
//  SCADA snapshot + event alarms coming from the simulator (trips, EMS actions).
// ============================================================================
namespace HybridPlant
{
    public class AlarmRecord
    {
        public string key;
        public string severity;   // Info | Warning | Critical
        public string unit;       // focus key
        public string message;
        public string time;
        public bool acked;
        public bool cleared;
    }

    public class AlarmManager
    {
        public const int MaxLog = 200;
        public readonly List<AlarmRecord> Log = new List<AlarmRecord>();            // newest first
        public readonly Dictionary<string, AlarmRecord> Active = new Dictionary<string, AlarmRecord>();
        public event Action<AlarmRecord> OnAlarm;

        string _clock = "";

        public int UnackedCount
        {
            get
            {
                int n = 0;
                foreach (var a in Log) if (!a.acked && a.severity != "Info") n++;
                return n;
            }
        }

        public string WorstActiveSeverity
        {
            get
            {
                string worst = "None";
                foreach (var a in Active.Values)
                {
                    if (a.severity == "Critical") return "Critical";
                    if (a.severity == "Warning") worst = "Warning";
                }
                return worst;
            }
        }

        public void AckAll()
        {
            foreach (var a in Log) a.acked = true;
        }

        public void Clear()
        {
            Log.Clear();
            Active.Clear();
        }

        void Push(AlarmRecord r)
        {
            Log.Insert(0, r);
            if (Log.Count > MaxLog) Log.RemoveAt(Log.Count - 1);
            OnAlarm?.Invoke(r);
        }

        public void AddEvent(PlantEvent e)
        {
            Push(new AlarmRecord
            {
                key = "EVT",
                severity = e.severity,
                unit = e.unit,
                message = e.message,
                time = e.TimeText(),
                acked = e.severity == "Info",
            });
        }

        /// <param name="logIt">false = standing alarm only (the simulator already logged an event)</param>
        void Check(string key, bool raise, bool clear, string severity, string unit, Func<string> msg, bool logIt = true)
        {
            bool active = Active.TryGetValue(key, out var rec);
            if (!active && raise)
            {
                rec = new AlarmRecord { key = key, severity = severity, unit = unit, message = msg(), time = _clock };
                Active[key] = rec;
                if (logIt) Push(rec);
                else rec.acked = true;
            }
            else if (active && clear)
            {
                Active.Remove(key);
                rec.cleared = true;
            }
        }

        public void Evaluate(PlantSnapshot s, PredictiveMaintenance pdm)
        {
            if (s == null) return;
            int h = (int)s.timeOfDay;
            int m = (int)((s.timeOfDay - h) * 60f);
            _clock = $"D{s.day} {h:00}:{m:00}";

            // ---- wind turbines
            if (s.wind?.turbines != null)
            {
                foreach (var tb in s.wind.turbines)
                {
                    var t = tb;
                    Check(t.id + ".VIB.W", t.vibration > 4.5f, t.vibration < 4.0f, "Warning", t.id,
                        () => $"{t.id} gearbox vibration HIGH {t.vibration:0.0} mm/s (ISO 10816 zone C)");
                    Check(t.id + ".VIB.C", t.vibration > 7.1f, t.vibration < 6.5f, "Critical", t.id,
                        () => $"{t.id} gearbox vibration DANGER {t.vibration:0.0} mm/s (zone D)");
                    float horizon = pdm != null ? pdm.Model.horizon_hours : 6f;
                    Check(t.id + ".PDM", t.failureProb > 0.6f && t.state != "Tripped", t.failureProb < 0.4f || t.state == "Tripped", "Warning", t.id,
                        () => $"AI PREDICTIVE: {t.id} gearbox failure risk {t.failureProb * 100f:0}% within {horizon:0} h" +
                              (t.rulHours >= 0f ? $", RUL ~{t.rulHours:0.0} h" : "") + " - schedule maintenance");
                    Check(t.id + ".TRIP", t.state == "Tripped", t.state != "Tripped", "Critical", t.id,
                        () => $"{t.id} is TRIPPED (out of service)", false);
                    Check(t.id + ".TEMP", t.genTemp > 85f, t.genTemp < 80f, "Warning", t.id,
                        () => $"{t.id} generator winding temperature high {t.genTemp:0} C");
                }
            }

            // ---- substation
            var sub = s.substation;
            if (sub != null)
            {
                Check("SUB.OIL.W", sub.oilTemp > 85f, sub.oilTemp < 80f, "Warning", PlantIds.SUB, () => $"Transformer top-oil temperature HIGH {sub.oilTemp:0} C");
                Check("SUB.OIL.C", sub.oilTemp > 95f, sub.oilTemp < 90f, "Critical", PlantIds.SUB, () => $"Transformer top-oil temperature CRITICAL {sub.oilTemp:0} C");
                Check("SUB.LOAD", sub.loadPercent > 100f, sub.loadPercent < 95f, "Warning", PlantIds.SUB, () => $"Transformer OVERLOAD {sub.loadPercent:0}%");
                Check("SUB.OFF", !sub.transformerOnline, sub.transformerOnline, "Critical", PlantIds.SUB, () => "Main transformer OFF - feeders de-energized (blackout)", false);
                Check("SUB.FREQ.L", sub.frequency < 49.5f, sub.frequency > 49.7f, "Warning", PlantIds.SUB, () => $"Under-frequency {sub.frequency:0.00} Hz");
                Check("SUB.FREQ.H", sub.frequency > 50.5f, sub.frequency < 50.3f, "Warning", PlantIds.SUB, () => $"Over-frequency {sub.frequency:0.00} Hz");
            }

            // ---- BESS
            var b = s.battery;
            if (b != null)
            {
                Check("BESS.TEMP", b.cellTemp > 45f, b.cellTemp < 42f, "Warning", PlantIds.BESS, () => $"BESS cell temperature HIGH {b.cellTemp:0.0} C");
                Check("BESS.TRIP", b.bmsTrip, !b.bmsTrip, "Critical", PlantIds.BESS, () => "BESS BMS trip active", false);
                Check("BESS.SOC", b.soc < 15f, b.soc > 20f, "Warning", PlantIds.BESS, () => $"BESS state of charge LOW {b.soc:0}%");
            }

            // ---- generator
            var g = s.generator;
            if (g != null)
            {
                Check("GEN.FUEL", g.fuelLevel < 20f, g.fuelLevel > 25f, "Warning", PlantIds.GEN, () => $"Generator fuel LOW {g.fuelLevel:0}%");
                Check("GEN.FAULT", g.state == "Fault", g.state != "Fault", "Critical", PlantIds.GEN, () => "Generator in FAULT", false);
                Check("GEN.EXH", g.exhaustTemp > 550f, g.exhaustTemp < 520f, "Warning", PlantIds.GEN, () => $"Generator exhaust temperature HIGH {g.exhaustTemp:0} C");
            }

            // ---- PV
            if (s.solar != null)
                Check("PV.INV", !s.solar.inverterOnline, s.solar.inverterOnline, "Critical", PlantIds.SOLAR, () => "PV inverter OFFLINE", false);

            // ---- feeders
            if (s.loads?.feeders != null)
            {
                foreach (var f in s.loads.feeders)
                {
                    var ff = f;
                    Check(ff.id + ".SHED", ff.shed, !ff.shed, "Warning", ff.id, () => $"Feeder {ff.id} {ff.name} disconnected by EMS", false);
                }
            }
        }
    }
}
