#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace HybridPlant.EditorTools
{
    public class PlantDashboardWindow : EditorWindow
    {
        Vector2 scroll;
        int tab;
        float hour = 12, wind = 8, soc = 65, extra;
        bool initialized;
        readonly string[] tabs = { "Overview", "Environment", "Equipment", "Scenarios" };
        readonly string[] weather = { "Clear", "Cloudy", "Storm" };
        readonly string[] faults = {
            PlantIds.FAULT_WT_TRIP, PlantIds.FAULT_WT_BEARING,
            PlantIds.FAULT_TR_COOLING, PlantIds.FAULT_PV_INVERTER,
            PlantIds.FAULT_BESS_THERMAL, PlantIds.FAULT_GEN_FAILSTART
        };

        [MenuItem("Window/Hybrid Plant/Dashboard")]
        public static void Open()
        {
            var inspector = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.InspectorWindow");
            var w = inspector != null
                ? GetWindow<PlantDashboardWindow>("Plant Dashboard", true, inspector)
                : GetWindow<PlantDashboardWindow>("Plant Dashboard");
            w.Show();
        }

        [InitializeOnLoadMethod]
        static void ScheduleOpen()
        {
            if (SessionState.GetBool("HybridPlant.DashboardOpened", false)) return;
            EditorApplication.delayCall += () =>
            {
                if (SessionState.GetBool("HybridPlant.DashboardOpened", false)) return;
                SessionState.SetBool("HybridPlant.DashboardOpened", true);
                Open();
            };
        }

        void OnEnable() { EditorApplication.update += Tick; }
        void OnDisable() { EditorApplication.update -= Tick; }
        void Tick() { if (EditorApplication.isPlaying) Repaint(); }

        void OnGUI()
        {
            EditorGUILayout.LabelField("Hybrid Plant Dashboard", EditorStyles.boldLabel);
            if (!EditorApplication.isPlaying)
            {
                initialized = false;
                EditorGUILayout.HelpBox("Open HybridPlant and press Play to view the simulation.", MessageType.Info);
                return;
            }
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null)
            {
                EditorGUILayout.HelpBox("No PlantController in the active scene.", MessageType.Warning);
                return;
            }
            var s = pc.State;
            if (!initialized)
            {
                hour = s.timeOfDay; soc = s.battery.soc;
                wind = s.windOverride < 0 ? s.wind.windSpeed : s.windOverride;
                initialized = true;
            }
            EditorGUILayout.LabelField(s.ClockText() + " | " + s.weather + " | " + pc.mode);
            tab = GUILayout.Toolbar(tab, tabs);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (tab == 0)
            {
                Metric("Generation", s.kpi.totalGeneration, "kW");
                Metric("Demand", s.loads.totalDemand, "kW");
                Metric("Served", s.loads.totalServed, "kW");
                Metric("Solar", s.solar.acPower, "kW");
                Metric("Wind", s.wind.totalPower, "kW");
                Metric("Generator", s.generator.power, "kW");
                Metric("Battery charge", s.battery.soc, "%");
                Metric("Frequency", s.substation.frequency, "Hz");
                Metric("Transformer load", s.substation.loadPercent, "%");
                Metric("Oil temperature", s.substation.oilTemp, "C");
                Metric("Renewable share", s.kpi.renewableShareNow, "%");
                foreach (var f in s.loads.feeders) Metric(f.name, f.served, "kW");
            }
            else if (pc.mode != DataSourceMode.InternalSimulator)
                EditorGUILayout.HelpBox("Controls are available in Internal Simulator mode.", MessageType.Info);
            else if (tab == 1)
            {
                hour = EditorGUILayout.Slider("Time of day", hour, 0, 23.99f);
                if (GUILayout.Button("Apply time")) pc.SetTimeOfDay(hour);
                EditorGUILayout.Space();
                foreach (var w in weather)
                    if (GUILayout.Toggle(s.weather == w, w, "Button") && s.weather != w) pc.SetWeather(w);
                wind = EditorGUILayout.Slider("Wind (m/s)", wind, 0, 30);
                if (GUILayout.Button("Apply wind")) pc.SetWindOverride(wind);
                if (GUILayout.Button("Automatic wind")) pc.SetWindOverride(-1);
                EditorGUILayout.LabelField("Simulation speed", pc.simSpeed.ToString("F0") + "x");
                foreach (float speed in new float[] { 1, 10, 60, 300 })
                    if (GUILayout.Button(speed.ToString("F0") + "x")) pc.SetSpeed(speed);
                if (GUILayout.Button(pc.paused ? "Resume" : "Pause")) pc.TogglePause();
            }
            else if (tab == 2)
            {
                EditorGUILayout.LabelField("Generator", s.generator.state + " / " + s.generator.mode);
                foreach (var cmd in new[] { "START", "STOP", "AUTO", "MANUAL" })
                    if (GUILayout.Button(cmd)) pc.GeneratorCommand(cmd);
                if (GUILayout.Button("Refuel")) pc.Refuel();
                soc = EditorGUILayout.Slider("Battery charge", soc, 0, 100);
                if (GUILayout.Button("Set charge")) pc.SetSoc(soc);
                foreach (var b in s.substation.breakers)
                    if (GUILayout.Button(b.name + (b.closed ? " | CLOSED" : " | OPEN")))
                        pc.SetBreaker(b.id, !b.closed);
                if (GUILayout.Button("Reset trips")) pc.ResetTrips();
                if (GUILayout.Button("EMS auto load: " + (s.emsAutoLoadManagement ? "ON" : "OFF")))
                    pc.SetEms(!s.emsAutoLoadManagement);
                if (GUILayout.Button("Restore feeders")) pc.RestoreFeeders();
            }
            else
            {
                extra = EditorGUILayout.Slider("Extra load (%)", extra, 0, 100);
                if (GUILayout.Button("Apply load 18:00 to 06:00")) pc.SetExtraLoad(extra, 18, 6);
                if (GUILayout.Button("Remove extra load")) pc.SetExtraLoad(0, 18, 6);
                foreach (var fault in faults)
                    if (GUILayout.Button(fault + (s.HasFault(fault) ? " ACTIVE" : ""))) pc.InjectFault(fault);
                if (GUILayout.Button("Clear faults")) pc.ClearFaults();
            }
            EditorGUILayout.EndScrollView();
        }

        static void Metric(string label, float value, string unit)
        {
            EditorGUILayout.LabelField(label, value.ToString("F1") + " " + unit);
        }
    }
}
#endif
