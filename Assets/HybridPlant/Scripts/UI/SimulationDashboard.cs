using UnityEngine;

namespace HybridPlant
{
    public class SimulationDashboard : MonoBehaviour
    {
        bool visible = true;
        int tab;
        float hour, wind = 8f, soc = 65f, extra;
        Vector2 scroll;
        Rect window;
        GUIStyle titleStyle;
        bool initialized;
        readonly string[] tabs = { "Overview", "Environment", "Equipment", "Scenarios" };
        readonly string[] weather = { "Clear", "Cloudy", "Storm" };
        readonly string[] faults = {
            PlantIds.FAULT_WT_TRIP, PlantIds.FAULT_WT_BEARING,
            PlantIds.FAULT_TR_COOLING, PlantIds.FAULT_PV_INVERTER,
            PlantIds.FAULT_BESS_THERMAL, PlantIds.FAULT_GEN_FAILSTART
        };


        static void CreateDashboard()
        {
            if (FindFirstObjectByType<SimulationDashboard>() != null) return;
            new GameObject("Simulation Dashboard").AddComponent<SimulationDashboard>();
        }

        void Update()
        {

            var pc = PlantController.Instance;
            if (!initialized && pc != null && pc.State != null)
            {
                hour = pc.State.timeOfDay;
                soc = pc.State.battery.soc;
                initialized = true;
            }
        }

        void OnGUI()
        {
            var pc = PlantController.Instance;
            if (pc == null || pc.State == null) return;
            float scale = Mathf.Clamp(Screen.height / 900f, 0.7f, 1.4f);
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            if (!visible)
            {
                if (GUI.Button(new Rect(12, 12, 160, 32), "Dashboard [F8]")) visible = true;
                GUI.matrix = old;
                return;
            }
            float width = Mathf.Min(440, Screen.width / scale - 24);
            float height = Mathf.Min(690, Screen.height / scale - 24);
            window = new Rect(12, 12, width, height);
            GUILayout.BeginArea(window, GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label("HYBRID PLANT | Dashboard", GUI.skin.box);
            if (GUILayout.Button("Hide [F8]", GUILayout.Width(85))) visible = false;
            GUILayout.EndHorizontal();
            tab = GUILayout.Toolbar(tab, tabs);
            scroll = GUILayout.BeginScrollView(scroll);
            var s = pc.State;
            GUILayout.Label(s.ClockText() + "    |    " + s.weather + "    |    " + pc.mode);
            GUILayout.Space(8);
            if (tab == 0)
            {
                GUILayout.Label("Generation  " + s.kpi.totalGeneration.ToString("F0") + " kW");
                GUILayout.Label("Demand  " + s.loads.totalDemand.ToString("F0") + " kW");
                GUILayout.Label("Served  " + s.loads.totalServed.ToString("F0") + " kW");
                GUILayout.Label("Solar  " + s.solar.acPower.ToString("F0") + " kW");
                GUILayout.Label("Wind  " + s.wind.totalPower.ToString("F0") + " kW");
                GUILayout.Label("Generator  " + s.generator.power.ToString("F0") + " kW | " + s.generator.state);
                GUILayout.Label("Battery  " + s.battery.soc.ToString("F1") + "% | " + s.battery.state);
                GUILayout.Label("Frequency  " + s.substation.frequency.ToString("F2") + " Hz");
                GUILayout.Label("Transformer load  " + s.substation.loadPercent.ToString("F1") + "%");
                GUILayout.Label("Oil temperature  " + s.substation.oilTemp.ToString("F1") + " C");
                GUILayout.Label("Renewable share  " + s.kpi.renewableShareNow.ToString("F1") + "%");
                GUILayout.Space(8);
                foreach (var f in s.loads.feeders)
                    GUILayout.Label(f.name + "  " + f.served.ToString("F0") + " / " + f.demand.ToString("F0") + " kW");
            }
            else if (pc.mode != DataSourceMode.InternalSimulator)
                GUILayout.Label("Controls available in Internal Simulator mode.");
            else if (tab == 1)
            {
                GUILayout.Label("Time of day  " + ((int)hour).ToString("00") + ":" + ((int)((hour % 1) * 60)).ToString("00"));
                hour = GUILayout.HorizontalSlider(hour, 0, 23.99f);
                if (GUILayout.Button("Apply time")) pc.SetTimeOfDay(hour);
                GUILayout.Space(10);
                GUILayout.Label("Weather");
                foreach (var w in weather)
                    if (GUILayout.Toggle(s.weather == w, w, GUI.skin.button) && s.weather != w) pc.SetWeather(w);
                GUILayout.Space(10);
                GUILayout.Label("Wind override  " + wind.ToString("F1") + " m/s");
                wind = GUILayout.HorizontalSlider(wind, 0, 30);
                if (GUILayout.Button("Apply wind")) pc.SetWindOverride(wind);
                if (GUILayout.Button("Automatic wind")) pc.SetWindOverride(-1);
                GUILayout.Space(10);
                GUILayout.Label("Simulation speed  " + pc.simSpeed.ToString("F0") + "x");
                GUILayout.BeginHorizontal();
                foreach (float speed in new float[] { 1, 10, 60, 300 })
                    if (GUILayout.Button(speed.ToString("F0") + "x")) pc.SetSpeed(speed);
                GUILayout.EndHorizontal();
                if (GUILayout.Button(pc.paused ? "Resume" : "Pause")) pc.TogglePause();
            }
            else if (tab == 2)
            {
                GUILayout.Label("Generator  " + s.generator.state + " / " + s.generator.mode);
                GUILayout.BeginHorizontal();
                foreach (var cmd in new[] { "START", "STOP", "AUTO", "MANUAL" })
                    if (GUILayout.Button(cmd)) pc.GeneratorCommand(cmd);
                GUILayout.EndHorizontal();
                if (GUILayout.Button("Refuel")) pc.Refuel();
                GUILayout.Label("Battery charge  " + soc.ToString("F0") + "%");
                soc = GUILayout.HorizontalSlider(soc, 0, 100);
                if (GUILayout.Button("Set charge")) pc.SetSoc(soc);
                GUILayout.Label("Breakers");
                foreach (var b in s.substation.breakers)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(b.name + (b.tripped ? " (tripped)" : ""), GUILayout.Width(210));
                    if (GUILayout.Button(b.closed ? "CLOSED" : "OPEN")) pc.SetBreaker(b.id, !b.closed);
                    GUILayout.EndHorizontal();
                }
                if (GUILayout.Button("Reset trips")) pc.ResetTrips();
                if (GUILayout.Button("EMS auto load: " + (s.emsAutoLoadManagement ? "ON" : "OFF")))
                    pc.SetEms(!s.emsAutoLoadManagement);
                if (GUILayout.Button("Restore feeders")) pc.RestoreFeeders();
            }
            else if (tab == 3)
            {
                GUILayout.Label("Extra industrial load  " + extra.ToString("F0") + "%");
                extra = GUILayout.HorizontalSlider(extra, 0, 100);
                if (GUILayout.Button("Apply extra load (18:00 to 06:00)")) pc.SetExtraLoad(extra, 18, 6);
                if (GUILayout.Button("Remove extra load")) pc.SetExtraLoad(0, 18, 6);
                GUILayout.Space(10);
                GUILayout.Label("Simulated faults");
                foreach (var fault in faults)
                    if (GUILayout.Button(fault + (s.HasFault(fault) ? "  ACTIVE" : ""))) pc.InjectFault(fault);
                if (GUILayout.Button("Clear all faults")) pc.ClearFaults();
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
            GUI.matrix = old;
        }
    }
}
