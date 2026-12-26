using System;
using System.Collections.Generic;
using HybridPlant.Mqtt;
using UnityEngine;

// ============================================================================
//  PlantController - the heart of the Digital Twin in the scene.
//  * Internal SCADA simulator mode: steps PlantModel locally (works offline).
//  * MQTT Live mode: mirrors snapshots published by the external Python SCADA
//    simulator and sends operator commands back over MQTT.
//  All views / HUD read PlantController.Instance.State every frame.
// ============================================================================
namespace HybridPlant
{
    public enum DataSourceMode { InternalSimulator, MqttLive }

    public class TrendBuffer
    {
        public const int Capacity = 240;          // 4 h at 1 sample / sim-minute
        public const float IntervalSim = 60f;
        public readonly float[] load = new float[Capacity], solar = new float[Capacity], wind = new float[Capacity],
                                gen = new float[Capacity], bess = new float[Capacity], soc = new float[Capacity];
        public int Count;
        public int Head; // next write index
        double _last = double.MinValue;

        public void Sample(PlantSnapshot s)
        {
            if (s.simSeconds < _last) { Count = 0; Head = 0; _last = double.MinValue; }
            if (s.simSeconds - _last < IntervalSim) return;
            _last = s.simSeconds;
            load[Head] = s.loads.totalServed;
            solar[Head] = s.flow.pvToBus;
            wind[Head] = s.flow.windToBus;
            gen[Head] = s.flow.genToBus;
            bess[Head] = s.flow.bessToBus;
            soc[Head] = s.battery.soc;
            Head = (Head + 1) % Capacity;
            Count = Mathf.Min(Count + 1, Capacity);
        }

        /// <summary>i = 0 oldest .. Count-1 newest</summary>
        public float Get(float[] series, int i) => series[(Head - Count + i + Capacity * 2) % Capacity];
    }

    [DefaultExecutionOrder(-100)]
    public class PlantController : MonoBehaviour
    {
        public static PlantController Instance { get; private set; }

        [Header("Data source")]
        public DataSourceMode mode = DataSourceMode.InternalSimulator;
        public MqttBridge mqtt;

        [Header("Simulation")]
        [Tooltip("Simulated seconds per real second")]
        public float simSpeed = 60f;
        public bool paused;
        [Range(0, 24)] public float startHour = 9f;
        public string startWeather = "Clear";

        [Header("Twin behaviour")]
        public bool autoFocusOnCritical = true;

        public PlantModel Model { get; private set; }
        public PlantSnapshot State { get; private set; }
        public readonly AlarmManager Alarms = new AlarmManager();
        public PredictiveMaintenance Pdm { get; private set; }
        public readonly TrendBuffer Trend = new TrendBuffer();
        public float SecondsSinceLastSnapshot { get; private set; }

        public event Action<AlarmRecord> CriticalAlarm;

        readonly List<PlantEvent> _remoteEvents = new List<PlantEvent>();

        void Awake()
        {
            Instance = this;
            // engineering numbers must look the same on any OS locale (decimal point, % sign)
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            System.Threading.Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            Application.runInBackground = true; // keep the twin (and MQTT) alive when the window is not focused
            Pdm = new PredictiveMaintenance();
            Model = new PlantModel();
            Model.S.weather = startWeather;
            // warm-up 2 h so that thermal states are realistic at start
            Model.SetTimeOfDay(startHour - 2f);
            Model.Advance(7200f);
            Model.Events.Clear();
            State = Model.S;
            Alarms.OnAlarm += a =>
            {
                if (a.severity == "Critical") CriticalAlarm?.Invoke(a);
            };
            if (mqtt == null) mqtt = GetComponent<MqttBridge>();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        void Update()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            SecondsSinceLastSnapshot += dt;

            if (mode == DataSourceMode.InternalSimulator)
            {
                if (!paused) Model.Advance(dt * simSpeed);
                State = Model.S;
                SecondsSinceLastSnapshot = 0f;
                foreach (var e in Model.Events) Alarms.AddEvent(e);
                Model.Events.Clear();
            }
            else
            {
                foreach (var e in _remoteEvents) Alarms.AddEvent(e);
                _remoteEvents.Clear();
            }

            Pdm.Update(State);
            Alarms.Evaluate(State, Pdm);
            Trend.Sample(State);
        }

        // ------------------------------------------------------------------ data source
        public void SetMode(DataSourceMode m)
        {
            if (m == mode) return;
            if (m == DataSourceMode.InternalSimulator)
            {
                // continue seamlessly from the last live snapshot
                var copy = PlantModel.CloneSnapshot(State);
                copy.source = "Unity-Internal";
                Model = new PlantModel(copy);
                State = Model.S;
            }
            else if (mqtt != null && !mqtt.IsConnected) mqtt.Connect();
            mode = m;
            Alarms.AddEvent(new PlantEvent { day = State.day, timeOfDay = State.timeOfDay, severity = "Info", unit = PlantIds.SUB, message = $"Data source switched to {m}" });
        }

        public void OnSnapshotReceived(PlantSnapshot s)
        {
            if (mode != DataSourceMode.MqttLive) return;
            var m = new PlantModel(s); // normalizes arrays
            // keep PdM outputs computed by the twin
            State = m.S;
            SecondsSinceLastSnapshot = 0f;
        }

        public void OnRemoteEvent(PlantEvent e) => _remoteEvents.Add(e);

        public void OnRemoteCommand(PlantCommand c)
        {
            if (mode == DataSourceMode.InternalSimulator) Model.Apply(c);
        }

        // ------------------------------------------------------------------ commands
        public void Send(PlantCommand c)
        {
            if (mode == DataSourceMode.InternalSimulator)
            {
                c.origin = "operator";
                Model.Apply(c);
            }
            else if (mqtt != null)
            {
                mqtt.PublishCommand(c);
            }
        }

        public void SetBreaker(string id, bool closed) => Send(new PlantCommand { cmd = "breaker", target = id, value = closed ? "close" : "open" });
        public void ToggleBreaker(string id) => SetBreaker(id, !State.IsClosed(id));
        public void InjectFault(string code) => Send(new PlantCommand { cmd = "fault", target = code });
        public void ClearFaults() => Send(new PlantCommand { cmd = "clear_faults" });
        public void ResetTrips() => Send(new PlantCommand { cmd = "reset_trips" });
        public void GeneratorCommand(string action) => Send(new PlantCommand { cmd = "generator", target = action });
        public void Refuel() => Send(new PlantCommand { cmd = "refuel" });
        public void SetWeather(string w) => Send(new PlantCommand { cmd = "weather", target = w });
        public void SetTimeOfDay(float h) => Send(new PlantCommand { cmd = "time", number = h });
        public void SetWindOverride(float v) => Send(new PlantCommand { cmd = "wind", number = v });
        public void SetEms(bool on) => Send(new PlantCommand { cmd = "ems", value = on ? "on" : "off" });
        public void RestoreFeeders() => Send(new PlantCommand { cmd = "restore_feeders" });
        public void SetSoc(float pct) => Send(new PlantCommand { cmd = "soc", number = pct });
        public void SetExtraLoad(float pct, float start, float end) =>
            Send(new PlantCommand { cmd = "extra_load", number = pct, number2 = start, number3 = end });

        /// <summary>Simulation speed; in MQTT live mode it is forwarded to the external SCADA simulator.</summary>
        public void SetSpeed(float speed)
        {
            simSpeed = speed;
            paused = false;
            if (mode == DataSourceMode.MqttLive) Send(new PlantCommand { cmd = "speed", number = speed });
        }

        public void TogglePause()
        {
            paused = !paused;
            if (mode == DataSourceMode.MqttLive) Send(new PlantCommand { cmd = "pause", value = paused ? "on" : "off" });
        }

        // ------------------------------------------------------------------ what-if
        public WhatIfResult[] RunWhatIf(WhatIfParams p)
        {
            var baseline = WhatIfEngine.Run(State, p, false);
            var scenario = WhatIfEngine.Run(State, p, true);
            return new[] { baseline, scenario };
        }
    }
}
