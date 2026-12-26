using System;
using System.Collections.Generic;

// ============================================================================
//  Hybrid Power Plant / Smart Microgrid - SCADA data model
//  All classes are JsonUtility-friendly (public fields, no properties) so the
//  exact same snapshot travels over MQTT (topic: hybridplant/state) between
//  the Python SCADA simulator and the Unity Digital Twin.
// ============================================================================
namespace HybridPlant
{
    public static class PlantIds
    {
        // Circuit breakers
        public const string CB_PV = "CB-PV";
        public const string CB_WIND = "CB-WT";
        public const string CB_GEN = "CB-GEN";
        public const string CB_BESS = "CB-BESS";
        public const string CB_TR = "CB-TR";
        public const string CB_F1 = "CB-F1";
        public const string CB_F2 = "CB-F2";
        public const string CB_F3 = "CB-F3";

        // Feeders
        public const string F1 = "F1"; // Residential
        public const string F2 = "F2"; // Industrial
        public const string F3 = "F3"; // Hospital / Commercial (critical)

        // Units (also used as camera focus keys)
        public const string SOLAR = "SOLAR";
        public const string WIND = "WIND";
        public const string GEN = "GEN";
        public const string BESS = "BESS";
        public const string SUB = "SUB";

        // Fault injection codes
        public const string FAULT_WT_TRIP = "WT2_TRIP";            // sudden trip of wind turbine WT-2
        public const string FAULT_WT_BEARING = "WT1_BEARING";      // progressive gearbox bearing wear on WT-1
        public const string FAULT_TR_COOLING = "TR_COOLING";       // transformer cooling fans failure
        public const string FAULT_PV_INVERTER = "PV_INVERTER";     // PV central inverter trip
        public const string FAULT_BESS_THERMAL = "BESS_THERMAL";   // battery cell overheating
        public const string FAULT_GEN_FAILSTART = "GEN_FAILSTART"; // generator fails to start
    }

    [Serializable]
    public class SolarData
    {
        public float ratedKWp = 800f;
        public float irradiance;      // W/m2
        public float panelTemp;       // degC
        public float dcVoltage;       // V
        public float dcPower;         // kW
        public float inverterEff;     // %
        public float availablePower;  // kW AC (before curtailment)
        public float acPower;         // kW AC delivered to bus
        public float curtailed;       // kW
        public bool inverterOnline = true;
    }

    [Serializable]
    public class TurbineData
    {
        public string id;
        public float ratedKW = 300f;
        public string state = "Running";  // Running | Idle | CutOut | Tripped
        public float windSpeed;           // m/s at hub
        public float rpm;                 // rotor rpm
        public float power;               // kW
        public float vibration;           // mm/s RMS (gearbox)
        public float genTemp;             // degC
        public float degradation;         // 0..1 hidden wear level (simulator ground truth)
        public float pitch;               // deg
        // filled by the Digital Twin analytics (predictive maintenance)
        public float failureProb;         // 0..1
        public float rulHours = -1f;      // remaining useful life estimate, -1 = n/a
    }

    [Serializable]
    public class WindData
    {
        public float windSpeed;   // m/s (met mast)
        public float windDir;     // deg (0 = from north)
        public float availablePower;
        public float totalPower;
        public float curtailed;
        public TurbineData[] turbines;
    }

    [Serializable]
    public class GeneratorData
    {
        public float ratedKW = 600f;
        public string state = "Standby";  // Standby | Starting | Running | Cooldown | Fault
        public string mode = "Auto";      // Auto | Manual
        public float power;               // kW
        public float fuelLevel = 80f;     // %
        public float fuelTankL = 3000f;
        public float fuelRateLph;         // L/h
        public float exhaustTemp = 30f;   // degC
        public float runHours = 1240f;
        public float stateTimer;          // s in current state
        public float stopConditionTimer;  // s
    }

    [Serializable]
    public class BatteryData
    {
        public float capacityKWh = 1500f;
        public float maxPowerKW = 500f;
        public float soc = 65f;          // %
        public float power;              // kW (+ discharge to bus, - charging)
        public string state = "Idle";    // Charging | Discharging | Idle | Tripped
        public float cellTemp = 25f;     // degC
        public float voltage = 790f;     // V DC
        public bool bmsTrip;
    }

    [Serializable]
    public class BreakerData
    {
        public string id;
        public string name;
        public bool closed = true;
        public bool tripped;     // opened by protection (needs reset)
    }

    [Serializable]
    public class SubstationData
    {
        public float ratingKVA = 1000f;
        public float powerFactor = 0.92f;
        public float loadKVA;
        public float loadPercent;
        public float oilTemp = 45f;      // top-oil degC
        public float hotSpotTemp = 55f;  // winding hot-spot degC
        public float agingFactor = 1f;   // IEEE C57.91 aging acceleration factor
        public float frequency = 50f;    // Hz
        public float busVoltageKV = 11f;
        public bool transformerOnline = true;
        public float overloadTimer;      // s above overload threshold
        public float freqTransient;      // Hz (decaying inertial dip)
        public BreakerData[] breakers;
    }

    [Serializable]
    public class FeederData
    {
        public string id;
        public string name;
        public bool critical;
        public float demand;     // kW requested by the feeder
        public float served;     // kW actually supplied
        public bool energized;
        public bool shed;        // disconnected by EMS (UFLS / overload management)
        public float shedTimer;  // s since shed (for restore logic)
    }

    [Serializable]
    public class LoadData
    {
        public FeederData[] feeders;
        public float totalDemand;
        public float totalServed;
        public float unserved;
        // What-If extra load (e.g. a new factory on the industrial feeder)
        public float extraLoadPct;      // % of total plant demand
        public float extraStartHour = 18f;
        public float extraEndHour = 6f;
        public bool extraActive;
    }

    [Serializable]
    public class FlowData
    {
        public float pvToBus;
        public float windToBus;
        public float genToBus;
        public float bessToBus;      // + discharge, - charge
        public float busToTransformer;
        public float f1, f2, f3;
    }

    [Serializable]
    public class KpiData
    {
        public float renewableShareNow;     // %
        public float renewableShareToday;   // %
        public float renewableKWhToday;
        public float generatorKWhToday;
        public float loadKWhToday;
        public float unservedKWhToday;
        public float fuelUsedTodayL;
        public float co2AvoidedKgToday;
        public float totalGeneration;       // kW now
    }

    /// <summary>Internal timers of the Energy Management System (kept in the snapshot so a
    /// What-If clone continues exactly from the live state).</summary>
    [Serializable]
    public class EmsData
    {
        public float ufTimer;            // s below under-frequency threshold
        public float shedCooldown;       // s until the next shed/restore action is allowed
        public float overloadMgmtTimer;  // s transformer above 105 %
        public float restoreTimer;       // s with enough margin to restore a feeder
        public float lastUnmet;          // kW not supplied in the previous step
        public string lastAction = "";
    }

    [Serializable]
    public class PlantEvent
    {
        public int day;
        public float timeOfDay;
        public string severity;  // Info | Warning | Critical
        public string unit;      // focus key (SOLAR, WT-1, GEN, BESS, SUB, F1 ...)
        public string message;

        public string TimeText()
        {
            int h = (int)timeOfDay;
            int m = (int)((timeOfDay - h) * 60f);
            return $"D{day} {h:00}:{m:00}";
        }
    }

    [Serializable]
    public class PlantSnapshot
    {
        public string source = "Unity-Internal";
        public double simSeconds = 8 * 3600; // absolute simulation time
        public int day = 1;
        public float timeOfDay = 8f;          // hours 0..24
        public string weather = "Clear";      // Clear | Cloudy | Storm
        public float windOverride = -1f;      // m/s, -1 = auto
        public float ambientTemp = 25f;
        public bool emsAutoLoadManagement = true;
        public SolarData solar = new SolarData();
        public WindData wind = new WindData();
        public GeneratorData generator = new GeneratorData();
        public BatteryData battery = new BatteryData();
        public SubstationData substation = new SubstationData();
        public LoadData loads = new LoadData();
        public FlowData flow = new FlowData();
        public KpiData kpi = new KpiData();
        public EmsData ems = new EmsData();
        public List<string> activeFaults = new List<string>();

        public static PlantSnapshot CreateDefault()
        {
            var s = new PlantSnapshot();
            s.wind.turbines = new[]
            {
                new TurbineData { id = "WT-1" },
                new TurbineData { id = "WT-2" },
                new TurbineData { id = "WT-3" },
            };
            s.substation.breakers = new[]
            {
                new BreakerData { id = PlantIds.CB_PV,   name = "Solar PV" },
                new BreakerData { id = PlantIds.CB_WIND, name = "Wind Farm" },
                new BreakerData { id = PlantIds.CB_GEN,  name = "Generator" },
                new BreakerData { id = PlantIds.CB_BESS, name = "Battery (BESS)" },
                new BreakerData { id = PlantIds.CB_TR,   name = "Main Transformer" },
                new BreakerData { id = PlantIds.CB_F1,   name = "F1 Residential" },
                new BreakerData { id = PlantIds.CB_F2,   name = "F2 Industrial" },
                new BreakerData { id = PlantIds.CB_F3,   name = "F3 Hospital" },
            };
            s.loads.feeders = new[]
            {
                new FeederData { id = PlantIds.F1, name = "Residential" },
                new FeederData { id = PlantIds.F2, name = "Industrial" },
                new FeederData { id = PlantIds.F3, name = "Hospital", critical = true },
            };
            return s;
        }

        public BreakerData Breaker(string id)
        {
            if (substation?.breakers == null) return null;
            foreach (var b in substation.breakers) if (b.id == id) return b;
            return null;
        }

        public bool IsClosed(string id)
        {
            var b = Breaker(id);
            return b != null && b.closed;
        }

        public FeederData Feeder(string id)
        {
            if (loads?.feeders == null) return null;
            foreach (var f in loads.feeders) if (f.id == id) return f;
            return null;
        }

        public bool HasFault(string code) => activeFaults != null && activeFaults.Contains(code);

        public string ClockText()
        {
            int h = (int)timeOfDay;
            int m = (int)((timeOfDay - h) * 60f);
            return $"Day {day}  {h:00}:{m:00}";
        }
    }

    /// <summary>Command message (topic hybridplant/cmd). Same format both directions.</summary>
    [Serializable]
    public class PlantCommand
    {
        public string cmd;     // breaker | generator | fault | clear_faults | weather | time | wind | extra_load | ems | refuel | reset_trips
        public string target;  // breaker id, fault code, START/STOP/AUTO/MANUAL ...
        public string value;   // open/close, on/off ...
        public float number;   // numeric argument
        public float number2;
        public float number3;
        public string origin = "unity";
    }
}
