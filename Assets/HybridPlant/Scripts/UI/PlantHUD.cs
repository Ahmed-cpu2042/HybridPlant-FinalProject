using System.Collections.Generic;
using System.Text;
using HybridPlant.Mqtt;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
#endif

namespace HybridPlant.UI
{
    /// <summary>
    /// SCADA-style operator HUD of the Digital Twin (built at runtime):
    ///  top KPI bar, unit cards + AI predictive maintenance, control tabs
    ///  (Control / Breakers / Faults / What-If / MQTT), live trend chart and alarm list.
    /// </summary>
    public class PlantHUD : MonoBehaviour
    {
        PlantController _pc;
        OrbitCameraRig _cam;
        MqttBridge _mqtt;
        Canvas _canvas;
        float _refresh;

        // top bar
        readonly Dictionary<string, Text> _chips = new Dictionary<string, Text>();
        Image _alarmChipBg;

        // unit cards
        class Card { public string key; public Image lamp; public Text body; }
        readonly List<Card> _cards = new List<Card>();
        Text _pdmText;
        readonly List<Image> _pdmBars = new List<Image>();

        // tabs
        readonly List<GameObject> _tabPanels = new List<GameObject>();
        readonly List<Button> _tabButtons = new List<Button>();

        // control tab
        readonly Dictionary<float, Button> _speedBtns = new Dictionary<float, Button>();
        Button _pauseBtn;
        readonly Dictionary<string, Button> _weatherBtns = new Dictionary<string, Button>();
        readonly Dictionary<float, Button> _windBtns = new Dictionary<float, Button>();
        Button _genAuto, _genManual, _emsBtn, _autoFocusBtn, _tourBtn;

        // breakers
        class BreakerUi { public Button btn; public Text state; }
        readonly Dictionary<string, BreakerUi> _breakers = new Dictionary<string, BreakerUi>();

        // faults
        readonly Dictionary<string, Button> _faultBtns = new Dictionary<string, Button>();

        // what-if
        Slider _wiLoad, _wiStart, _wiEnd;
        Text _wiLoadT, _wiStartT, _wiEndT, _wiResult;
        string _wiWeather = "Current";
        float _wiHorizon = 24f;
        readonly Dictionary<string, Button> _wiWeatherBtns = new Dictionary<string, Button>();
        readonly Dictionary<float, Button> _wiHorizonBtns = new Dictionary<float, Button>();
        UILineChart _wiChartKW, _wiChartPct;
        UILineChart.Series _wiDem, _wiRen, _wiGen, _wiBat, _wiSoc, _wiTr;

        // mqtt
        InputField _host, _port;
        Text _mqttStatus;
        Button _btnInternal, _btnLive, _btnPublish;

        // bottom
        UILineChart _trend;
        UILineChart.Series _sLoad, _sSolar, _sWind, _sGen, _sBess;
        Text _alarmList, _alarmHeader;

        // banner
        GameObject _banner;
        Text _bannerText;
        Image _bannerBg;
        float _bannerTimer;

        static readonly float[] Buf = new float[TrendBuffer.Capacity];

        void Start()
        {
            _pc = PlantController.Instance != null ? PlantController.Instance : FindFirstObjectByType<PlantController>();
            _cam = FindFirstObjectByType<OrbitCameraRig>();
            _mqtt = _pc != null ? _pc.mqtt : FindFirstObjectByType<MqttBridge>();
            EnsureEventSystem();
            Build();
            if (_pc != null) _pc.CriticalAlarm += ShowBanner;
        }

        void OnDestroy()
        {
            if (_pc != null) _pc.CriticalAlarm -= ShowBanner;
        }

        static void EnsureEventSystem()
        {
            if (FindFirstObjectByType<EventSystem>() != null) return;
            var go = new GameObject("EventSystem", typeof(EventSystem));
#if ENABLE_INPUT_SYSTEM
            go.AddComponent<InputSystemUIInputModule>();
#else
            go.AddComponent<StandaloneInputModule>();
#endif
        }

        // =====================================================================
        //  BUILD
        // =====================================================================
        void Build()
        {
            var cgo = new GameObject("HUD Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            cgo.transform.SetParent(transform, false);
            _canvas = cgo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 10;
            var scaler = cgo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            var root = cgo.transform;

            BuildTopBar(root);
            BuildLeft(root);
            BuildRight(root);
            BuildBottom(root);
            BuildBanner(root);
        }

        // ---------------------------------------------------------------- top bar
        void BuildTopBar(Transform root)
        {
            var bar = UIKit.Panel(root, "TopBar", UIKit.PanelBg);
            UIKit.Place(bar.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), Vector2.zero, new Vector2(0, 60));
            UIKit.HLayout(bar.gameObject, 6, 6);

            var title = UIKit.Rect("Title", bar.transform);
            UIKit.VLayout(title.gameObject, 0);
            UIKit.LE(title.gameObject, prefW: 420);
            var t1 = UIKit.Label(title, "HYBRID POWER PLANT  |  DIGITAL TWIN", 19, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIKit.LE(t1.gameObject, prefH: 26);
            var t2 = UIKit.Label(title, "Solar PV  +  Wind  +  Genset  +  BESS  +  Substation   (SCADA / MQTT)", 12, UIKit.TextDim);
            UIKit.LE(t2.gameObject, prefH: 18);

            Chip(bar.transform, "CLOCK", "SIM CLOCK", 170);
            Chip(bar.transform, "WEATHER", "WEATHER", 110);
            Chip(bar.transform, "SOURCE", "DATA SOURCE", 170);
            Chip(bar.transform, "GEN", "GENERATION", 130);
            Chip(bar.transform, "LOAD", "LOAD SERVED", 130);
            Chip(bar.transform, "REN", "RENEWABLE NOW / TODAY", 190);
            Chip(bar.transform, "FREQ", "FREQUENCY", 110);
            Chip(bar.transform, "FUEL", "FUEL TODAY / CO2 AVOIDED", 200);
            _alarmChipBg = Chip(bar.transform, "ALARMS", "ALARMS", 120);
        }

        Image Chip(Transform parent, string key, string caption, float width)
        {
            var bg = UIKit.Panel(parent, "Chip " + key, UIKit.CardBg);
            UIKit.LE(bg.gameObject, prefW: width);
            UIKit.VLayout(bg.gameObject, 0, 4);
            var c = UIKit.Label(bg.transform, caption, 11, UIKit.TextDim, TextAnchor.MiddleCenter);
            UIKit.LE(c.gameObject, prefH: 14);
            var v = UIKit.Label(bg.transform, "--", 17, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            UIKit.LE(v.gameObject, prefH: 26);
            _chips[key] = v;
            if (key == "ALARMS")
            {
                var b = bg.gameObject.AddComponent<Button>();
                b.targetGraphic = bg;
                b.onClick.AddListener(() => _pc?.Alarms.AckAll());
            }
            return bg;
        }

        // ---------------------------------------------------------------- left: unit cards
        void BuildLeft(Transform root)
        {
            var panel = UIKit.Rect("LeftPanel", root);
            panel.anchorMin = new Vector2(0, 0);
            panel.anchorMax = new Vector2(0, 1);
            panel.pivot = new Vector2(0, 1);
            panel.offsetMin = new Vector2(8, 232);
            panel.offsetMax = new Vector2(388, -68);
            var vl = UIKit.VLayout(panel.gameObject, 6);
            vl.childControlHeight = true;

            AddCard(panel, PlantIds.SOLAR, "SOLAR PV FARM  (800 kWp)");
            AddCard(panel, PlantIds.WIND, "WIND FARM  (3 x 300 kW)");
            AddCard(panel, PlantIds.GEN, "BACKUP GENERATOR  (600 kW)");
            AddCard(panel, PlantIds.BESS, "BESS  (1.5 MWh / 500 kW)");
            AddCard(panel, PlantIds.SUB, "SUBSTATION  (1000 kVA, 0.69/11 kV)");

            // AI predictive maintenance card
            var card = UIKit.Panel(panel, "Card PdM", UIKit.CardBg);
            UIKit.VLayout(card.gameObject, 3, 8);
            var head = UIKit.Label(card.transform, "AI PREDICTIVE MAINTENANCE  (gearbox)", 14, new Color(0.85f, 0.6f, 1f), TextAnchor.MiddleLeft, FontStyle.Bold);
            UIKit.LE(head.gameObject, prefH: 20);
            for (int i = 0; i < 3; i++)
            {
                var row = UIKit.Rect("PdM bar", card.transform);
                UIKit.LE(row.gameObject, prefH: 8);
                var bg = UIKit.Panel(row, "bg", new Color(1, 1, 1, 0.07f));
                UIKit.Stretch(bg.rectTransform, 0, 0, 0, 0);
                var fill = UIKit.Panel(row, "fill", Palette.Ok);
                fill.rectTransform.anchorMin = new Vector2(0, 0);
                fill.rectTransform.anchorMax = new Vector2(0.05f, 1);
                fill.rectTransform.offsetMin = fill.rectTransform.offsetMax = Vector2.zero;
                _pdmBars.Add(fill);
            }
            _pdmText = UIKit.Label(card.transform, "", 13, Color.white);
            UIKit.LE(_pdmText.gameObject, prefH: 58);
        }

        void AddCard(Transform parent, string key, string title)
        {
            var bg = UIKit.Panel(parent, "Card " + key, UIKit.CardBg);
            var btn = bg.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            var cb = btn.colors; cb.highlightedColor = new Color(0.8f, 0.92f, 1f); cb.selectedColor = Color.white; btn.colors = cb;
            btn.onClick.AddListener(() => _cam?.Focus(key));
            UIKit.VLayout(bg.gameObject, 2, 8);

            var head = UIKit.Rect("Head", bg.transform);
            UIKit.HLayout(head.gameObject, 8);
            UIKit.LE(head.gameObject, prefH: 20);
            var lamp = UIKit.Panel(head, "Lamp", Palette.Ok);
            UIKit.LE(lamp.gameObject, prefW: 12, prefH: 12);
            lamp.GetComponent<LayoutElement>().minHeight = 12;
            var t = UIKit.Label(head, title, 14, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold);
            UIKit.LE(t.gameObject, flexW: 1);
            var body = UIKit.Label(bg.transform, "", 13, new Color(0.88f, 0.93f, 1f));
            body.lineSpacing = 1.05f;
            _cards.Add(new Card { key = key, lamp = lamp, body = body });
        }

        // ---------------------------------------------------------------- right: tabs
        void BuildRight(Transform root)
        {
            var panel = UIKit.Panel(root, "RightPanel", UIKit.PanelBg);
            var rt = panel.rectTransform;
            rt.anchorMin = new Vector2(1, 0);
            rt.anchorMax = new Vector2(1, 1);
            rt.pivot = new Vector2(1, 1);
            rt.offsetMin = new Vector2(-438, 232);
            rt.offsetMax = new Vector2(-8, -68);

            var tabs = UIKit.Rect("Tabs", panel.transform);
            tabs.anchorMin = new Vector2(0, 1); tabs.anchorMax = new Vector2(1, 1); tabs.pivot = new Vector2(0.5f, 1);
            tabs.offsetMin = new Vector2(6, -40); tabs.offsetMax = new Vector2(-6, -6);
            UIKit.HLayout(tabs.gameObject, 4).childForceExpandWidth = true;

            var content = UIKit.Rect("Content", panel.transform);
            UIKit.Stretch(content, 10, 10, 48, 8);

            string[] names = { "CONTROL", "BREAKERS", "FAULTS", "WHAT-IF", "MQTT" };
            for (int i = 0; i < names.Length; i++)
            {
                int idx = i;
                var b = UIKit.Button(tabs, names[i], () => SelectTab(idx), 13, 32);
                _tabButtons.Add(b);
                var p = UIKit.Rect("Tab " + names[i], content);
                UIKit.Stretch(p, 0, 0, 0, 0);
                UIKit.VLayout(p.gameObject, 5);
                _tabPanels.Add(p.gameObject);
            }
            BuildControlTab(_tabPanels[0].transform);
            BuildBreakerTab(_tabPanels[1].transform);
            BuildFaultTab(_tabPanels[2].transform);
            BuildWhatIfTab(_tabPanels[3].transform);
            BuildMqttTab(_tabPanels[4].transform);
            SelectTab(0);
        }

        void SelectTab(int i)
        {
            for (int k = 0; k < _tabPanels.Count; k++)
            {
                _tabPanels[k].SetActive(k == i);
                UIKit.SetButton(_tabButtons[k], k == i);
            }
        }

        void BuildControlTab(Transform p)
        {
            UIKit.Header(p, "SIMULATION CLOCK & WEATHER");
            var r1 = UIKit.Row(p, "Time");
            foreach (var h in new[] { 6f, 9f, 12f, 15f })
                UIKit.Button(r1, $"{h:00}:00", () => _pc.SetTimeOfDay(h), 13);
            var r1b = UIKit.Row(p, "");
            UIKit.LE(UIKit.Label(r1b, "", 12, Color.white).gameObject, prefW: 78);
            foreach (var h in new[] { 18f, 20f, 22f, 2f })
                UIKit.Button(r1b, $"{h:00}:00", () => _pc.SetTimeOfDay(h), 13);

            var r2 = UIKit.Row(p, "Speed");
            foreach (var sp in new[] { 1f, 10f, 60f, 300f, 900f })
            {
                float s = sp;
                _speedBtns[s] = UIKit.Button(r2, s + "x", () => _pc.SetSpeed(s), 13);
            }
            _pauseBtn = UIKit.Button(r2, "||", () => _pc.TogglePause(), 13);

            var r3 = UIKit.Row(p, "Weather");
            foreach (var w in new[] { "Clear", "Cloudy", "Storm" })
                _weatherBtns[w] = UIKit.Button(r3, w, () => _pc.SetWeather(w), 13);

            var r4 = UIKit.Row(p, "Wind m/s");
            foreach (var v in new[] { -1f, 4f, 9f, 14f, 27f })
            {
                float vv = v;
                _windBtns[vv] = UIKit.Button(r4, vv < 0 ? "Auto" : vv.ToString("0"), () => _pc.SetWindOverride(vv), 13);
            }

            UIKit.Header(p, "BACKUP GENERATOR");
            var r5 = UIKit.Row(p, "Mode");
            _genAuto = UIKit.Button(r5, "AUTO", () => _pc.GeneratorCommand("AUTO"), 13);
            _genManual = UIKit.Button(r5, "MANUAL", () => _pc.GeneratorCommand("MANUAL"), 13);
            UIKit.Button(r5, "Refuel", () => _pc.Refuel(), 13);
            var r6 = UIKit.Row(p, "Command");
            UIKit.Button(r6, "START", () => _pc.GeneratorCommand("START"), 13, 30, new Color(0.12f, 0.35f, 0.2f));
            UIKit.Button(r6, "STOP", () => _pc.GeneratorCommand("STOP"), 13, 30, UIKit.Danger);

            UIKit.Header(p, "ENERGY MANAGEMENT SYSTEM");
            var r7 = UIKit.Row(p, "EMS");
            _emsBtn = UIKit.Button(r7, "Auto load mgmt: ON", () => _pc.SetEms(!_pc.State.emsAutoLoadManagement), 13);
            UIKit.Button(r7, "Restore feeders", () => _pc.RestoreFeeders(), 13);

            UIKit.Header(p, "CAMERA");
            var r8 = UIKit.Row(p, "View");
            UIKit.Button(r8, "Overview", () => _cam?.Overview(), 13);
            _autoFocusBtn = UIKit.Button(r8, "Focus on alarm", () => _pc.autoFocusOnCritical = !_pc.autoFocusOnCritical, 13);
            _tourBtn = UIKit.Button(r8, "Tour", () => { if (_cam != null) _cam.autoOrbit = !_cam.autoOrbit; }, 13);
            var help = UIKit.Label(p, "Mouse: drag = orbit, wheel = zoom, middle = pan.  Keys: 1-8 focus units, 0 overview, T tour, H hide HUD.  Click a unit to focus, click a breaker to toggle it.", 12, UIKit.TextDim);
            UIKit.LE(help.gameObject, prefH: 44);
        }

        void BuildBreakerTab(Transform p)
        {
            UIKit.Header(p, "CIRCUIT BREAKERS  (click to open / close)");
            string[] ids = { PlantIds.CB_PV, PlantIds.CB_WIND, PlantIds.CB_GEN, PlantIds.CB_BESS, PlantIds.CB_TR, PlantIds.CB_F1, PlantIds.CB_F2, PlantIds.CB_F3 };
            string[] names = { "Solar PV incomer", "Wind farm collector", "Generator incomer", "BESS incomer", "Main transformer", "F1 Residential", "F2 Industrial", "F3 Hospital (critical)" };
            for (int i = 0; i < ids.Length; i++)
            {
                string id = ids[i];
                var row = UIKit.Row(p, id, 34, 74);
                var n = UIKit.Label(row, names[i], 13, Color.white);
                UIKit.LE(n.gameObject, flexW: 1);
                var b = UIKit.Button(row, "CLOSED", () => _pc.ToggleBreaker(id), 13, 30);
                b.GetComponent<LayoutElement>().flexibleWidth = -1;
                b.GetComponent<LayoutElement>().preferredWidth = 120;
                _breakers[id] = new BreakerUi { btn = b, state = b.GetComponentInChildren<Text>() };
            }
            var r = UIKit.Row(p, "", 34, 0);
            UIKit.Button(r, "RESET PROTECTION TRIPS", () => _pc.ResetTrips(), 13, 32, new Color(0.35f, 0.25f, 0.05f));
            var note = UIKit.Label(p, "Green = closed / energized, red = open, blinking red = tripped by protection.\nOpening CB-TR blacks out all feeders; opening a source breaker forces the EMS to re-dispatch the remaining sources.", 12, UIKit.TextDim);
            UIKit.LE(note.gameObject, prefH: 62);
        }

        void BuildFaultTab(Transform p)
        {
            UIKit.Header(p, "FAULT INJECTION  (Digital Twin use cases)");
            AddFault(p, PlantIds.FAULT_WT_TRIP, "Trip wind turbine WT-2", "Converter fault -> rotor brakes, EMS re-dispatches BESS / generator");
            AddFault(p, PlantIds.FAULT_WT_BEARING, "Gearbox bearing wear WT-1", "Progressive vibration rise -> AI predicts failure before the trip");
            AddFault(p, PlantIds.FAULT_TR_COOLING, "Transformer cooling failure", "Fans stop -> oil temperature rises -> EMS sheds load");
            AddFault(p, PlantIds.FAULT_PV_INVERTER, "PV central inverter trip", "Solar output lost instantly");
            AddFault(p, PlantIds.FAULT_BESS_THERMAL, "BESS cell overheating", "Thermal rise -> BMS trip opens CB-BESS");
            AddFault(p, PlantIds.FAULT_GEN_FAILSTART, "Generator fail-to-start", "Next start attempt fails -> UFLS protects the grid");

            UIKit.Header(p, "SCENARIOS");
            var r = UIKit.Row(p, "", 34, 0);
            UIKit.Button(r, "Night + calm + WT-2 trip", () =>
            {
                _pc.SetTimeOfDay(21f);
                _pc.SetWindOverride(6f);
                _pc.SetSoc(28f);
                _pc.InjectFault(PlantIds.FAULT_WT_TRIP);
                _cam?.Focus("WT-2");
            }, 13, 32, new Color(0.3f, 0.15f, 0.4f));
            UIKit.Button(r, "Evening peak overload", () =>
            {
                _pc.SetTimeOfDay(18.5f);
                _pc.SetExtraLoad(80f, 18f, 23f);
                _pc.InjectFault(PlantIds.FAULT_TR_COOLING);
                _cam?.Focus(PlantIds.SUB);
            }, 13, 32, new Color(0.3f, 0.15f, 0.4f));
            var r2 = UIKit.Row(p, "", 38, 0);
            UIKit.Button(r2, "CLEAR ALL FAULTS  (maintenance done)", () => { _pc.ClearFaults(); _pc.SetWindOverride(-1f); _pc.SetExtraLoad(0f, 18f, 6f); }, 14, 36, new Color(0.1f, 0.4f, 0.25f));
        }

        void AddFault(Transform p, string code, string title, string desc)
        {
            var b = UIKit.Button(p, $"<b>{title}</b>\n<size=11>{desc}</size>", () => _pc.InjectFault(code), 13, 46);
            b.GetComponentInChildren<Text>().alignment = TextAnchor.MiddleLeft;
            b.GetComponentInChildren<Text>().rectTransform.offsetMin = new Vector2(10, 2);
            _faultBtns[code] = b;
        }

        void BuildWhatIfTab(Transform p)
        {
            UIKit.Header(p, "WHAT-IF SIMULATION  (fast-forward the twin)");
            var r1 = UIKit.Row(p, "Extra load");
            _wiLoad = UIKit.Slider(r1, 0, 100, 40, true, v => _wiLoadT.text = $"+{v:0}%");
            _wiLoadT = UIKit.Label(r1, "+40%", 13, Color.white, TextAnchor.MiddleRight);
            UIKit.LE(_wiLoadT.gameObject, prefW: 52);
            var r2 = UIKit.Row(p, "From");
            _wiStart = UIKit.Slider(r2, 0, 23, 18, true, v => _wiStartT.text = $"{v:00}:00");
            _wiStartT = UIKit.Label(r2, "18:00", 13, Color.white, TextAnchor.MiddleRight);
            UIKit.LE(_wiStartT.gameObject, prefW: 52);
            var r3 = UIKit.Row(p, "To");
            _wiEnd = UIKit.Slider(r3, 0, 23, 6, true, v => _wiEndT.text = $"{v:00}:00");
            _wiEndT = UIKit.Label(r3, "06:00", 13, Color.white, TextAnchor.MiddleRight);
            UIKit.LE(_wiEndT.gameObject, prefW: 52);

            var r4 = UIKit.Row(p, "Weather");
            foreach (var w in new[] { "Current", "Clear", "Cloudy", "Storm" })
                _wiWeatherBtns[w] = UIKit.Button(r4, w, () => _wiWeather = w, 12);
            var r5 = UIKit.Row(p, "Horizon");
            foreach (var h in new[] { 12f, 24f, 48f })
            {
                float hh = h;
                _wiHorizonBtns[hh] = UIKit.Button(r5, hh + " h", () => _wiHorizon = hh, 12);
            }

            var r6 = UIKit.Row(p, "", 36, 0);
            UIKit.Button(r6, "RUN WHAT-IF", RunWhatIf, 14, 34, new Color(0.1f, 0.38f, 0.55f));
            UIKit.Button(r6, "Apply live", () => _pc.SetExtraLoad(_wiLoad.value, _wiStart.value, _wiEnd.value), 13, 34);
            UIKit.Button(r6, "Remove", () => _pc.SetExtraLoad(0f, _wiStart.value, _wiEnd.value), 13, 34);

            _wiResult = UIKit.Label(p, "Choose a scenario and press RUN. The twin clones the live plant state and simulates the next hours with the same physics, EMS and protection logic.", 12, new Color(0.9f, 0.94f, 1f));
            UIKit.LE(_wiResult.gameObject, prefH: 172);

            var legend = UIKit.Label(p, $"<color=#{Palette.Hex(Palette.Load)}>Demand</color>  <color=#{Palette.Hex(Palette.Wind)}>Renewable</color>  <color=#{Palette.Hex(Palette.Gen)}>Generator</color>  <color=#{Palette.Hex(Palette.Bess)}>BESS</color>   kW", 11, UIKit.TextDim);
            UIKit.LE(legend.gameObject, prefH: 14);
            _wiChartKW = NewChart(p, 78);
            _wiDem = _wiChartKW.AddSeries("Demand", Palette.Load, 2f);
            _wiRen = _wiChartKW.AddSeries("Renewable", Palette.Wind, 2f);
            _wiGen = _wiChartKW.AddSeries("Generator", Palette.Gen, 2f);
            _wiBat = _wiChartKW.AddSeries("BESS", Palette.Bess, 1.5f);
            var legend2 = UIKit.Label(p, $"<color=#{Palette.Hex(Palette.Bess)}>Battery SoC %</color>   <color=#{Palette.Hex(Palette.Crit)}>Transformer load %</color>   (dashed = 100 %)", 11, UIKit.TextDim);
            UIKit.LE(legend2.gameObject, prefH: 14);
            _wiChartPct = NewChart(p, 62);
            _wiChartPct.autoScale = false; _wiChartPct.yMin = 0; _wiChartPct.yMax = 130;
            _wiChartPct.markers = new[] { 100f };
            _wiSoc = _wiChartPct.AddSeries("SoC", Palette.Bess, 2f);
            _wiTr = _wiChartPct.AddSeries("Transformer", Palette.Crit, 2f);
        }

        UILineChart NewChart(Transform parent, float height)
        {
            var bg = UIKit.Panel(parent, "Chart", new Color(0.02f, 0.035f, 0.06f, 1f));
            UIKit.LE(bg.gameObject, prefH: height);
            var rt = UIKit.Rect("Lines", bg.transform);
            UIKit.Stretch(rt, 4, 4, 4, 4);
            var chart = rt.gameObject.AddComponent<UILineChart>();
            chart.raycastTarget = false;
            return chart;
        }

        void RunWhatIf()
        {
            var prm = new WhatIfParams
            {
                extraLoadPct = _wiLoad.value,
                startHour = _wiStart.value,
                endHour = _wiEnd.value,
                weather = _wiWeather,
                horizonHours = _wiHorizon,
                emsAuto = _pc.State.emsAutoLoadManagement,
            };
            var res = _pc.RunWhatIf(prm);
            var b = res[0];
            var s = res[1];
            _wiResult.text = WhatIfEngine.Report(b, s);

            int n = s.samples.Count;
            var dem = new float[n]; var ren = new float[n]; var gen = new float[n]; var bat = new float[n]; var soc = new float[n]; var tr = new float[n];
            for (int i = 0; i < n; i++)
            {
                var x = s.samples[i];
                dem[i] = x.load; ren[i] = x.renewable; gen[i] = x.generator; bat[i] = x.battery; soc[i] = x.soc; tr[i] = x.transformerPct;
            }
            _wiChartKW.SetData(_wiDem, dem, n); _wiChartKW.SetData(_wiRen, ren, n); _wiChartKW.SetData(_wiGen, gen, n); _wiChartKW.SetData(_wiBat, bat, n);
            _wiChartKW.Refresh();
            _wiChartPct.SetData(_wiSoc, soc, n); _wiChartPct.SetData(_wiTr, tr, n);
            _wiChartPct.Refresh();
        }

        void BuildMqttTab(Transform p)
        {
            UIKit.Header(p, "DATA SOURCE");
            var r0 = UIKit.Row(p, "Mode", 34);
            _btnInternal = UIKit.Button(r0, "Internal simulator", () => _pc.SetMode(DataSourceMode.InternalSimulator), 13, 32);
            _btnLive = UIKit.Button(r0, "MQTT live (SCADA)", () => _pc.SetMode(DataSourceMode.MqttLive), 13, 32);

            UIKit.Header(p, "MQTT BROKER");
            var r1 = UIKit.Row(p, "Host");
            _host = UIKit.Input(r1, _mqtt != null ? _mqtt.host : "127.0.0.1");
            var r2 = UIKit.Row(p, "Port");
            _port = UIKit.Input(r2, _mqtt != null ? _mqtt.port.ToString() : "1883", 90);
            var r3 = UIKit.Row(p, "", 34, 0);
            UIKit.Button(r3, "CONNECT", () =>
            {
                if (_mqtt == null) return;
                _mqtt.host = _host.text.Trim();
                if (int.TryParse(_port.text.Trim(), out var prt)) _mqtt.port = prt;
                _mqtt.Connect();
            }, 13, 32, new Color(0.12f, 0.35f, 0.2f));
            UIKit.Button(r3, "DISCONNECT", () => _mqtt?.Disconnect(), 13, 32, UIKit.Danger);
            var r4 = UIKit.Row(p, "Publish");
            _btnPublish = UIKit.Button(r4, "Telemetry: ON", () => { if (_mqtt != null) _mqtt.publishTelemetry = !_mqtt.publishTelemetry; }, 13);

            _mqttStatus = UIKit.Label(p, "", 13, Color.white);
            UIKit.LE(_mqttStatus.gameObject, prefH: 52);

            var info = UIKit.Label(p,
                "<b>Topics</b> (base <i>hybridplant</i>)\n" +
                "  hybridplant/state  - full SCADA snapshot (JSON)\n" +
                "  hybridplant/cmd    - commands (breaker, generator, fault ...)\n" +
                "  hybridplant/events - alarms & EMS actions\n" +
                "  hybridplant/solar | wind | generator | bess | substation | loads | kpi\n\n" +
                "<b>Internal</b>: Unity runs the SCADA model and publishes telemetry (for Node-RED / Power BI / DB).\n" +
                "<b>MQTT live</b>: Unity mirrors the Python SCADA simulator (Tools/scada_simulator) and sends commands back.",
                12, UIKit.TextDim);
            UIKit.LE(info.gameObject, prefH: 190);
        }

        // ---------------------------------------------------------------- bottom: trend + alarms
        void BuildBottom(Transform root)
        {
            var trend = UIKit.Panel(root, "TrendPanel", UIKit.PanelBg);
            var rt = trend.rectTransform;
            rt.anchorMin = new Vector2(0, 0); rt.anchorMax = new Vector2(0, 0); rt.pivot = new Vector2(0, 0);
            rt.anchoredPosition = new Vector2(8, 8);
            rt.sizeDelta = new Vector2(820, 216);
            var title = UIKit.Label(trend.transform, "", 13, Color.white, TextAnchor.UpperLeft, FontStyle.Bold);
            UIKit.Stretch(title.rectTransform, 10, 10, 6, 190);
            title.text = $"LIVE POWER TREND (last 4 h, kW)    <color=#{Palette.Hex(Palette.Load)}>Load</color>   <color=#{Palette.Hex(Palette.Solar)}>Solar</color>   <color=#{Palette.Hex(Palette.Wind)}>Wind</color>   <color=#{Palette.Hex(Palette.Gen)}>Generator</color>   <color=#{Palette.Hex(Palette.Bess)}>BESS (+dis / -chg)</color>";
            var bg = UIKit.Panel(trend.transform, "ChartBg", new Color(0.02f, 0.035f, 0.06f, 1f));
            UIKit.Stretch(bg.rectTransform, 10, 10, 30, 10);
            var lines = UIKit.Rect("Lines", bg.transform);
            UIKit.Stretch(lines, 4, 4, 4, 4);
            _trend = lines.gameObject.AddComponent<UILineChart>();
            _trend.raycastTarget = false;
            _sLoad = _trend.AddSeries("Load", Palette.Load, 2.2f);
            _sSolar = _trend.AddSeries("Solar", Palette.Solar, 2f);
            _sWind = _trend.AddSeries("Wind", Palette.Wind, 2f);
            _sGen = _trend.AddSeries("Gen", Palette.Gen, 2f);
            _sBess = _trend.AddSeries("BESS", Palette.Bess, 1.6f);

            var alarms = UIKit.Panel(root, "AlarmPanel", UIKit.PanelBg);
            var art = alarms.rectTransform;
            art.anchorMin = new Vector2(0, 0); art.anchorMax = new Vector2(1, 0); art.pivot = new Vector2(0.5f, 0);
            art.offsetMin = new Vector2(836, 8);
            art.offsetMax = new Vector2(-8, 224);
            _alarmHeader = UIKit.Label(alarms.transform, "ALARMS & EVENTS", 13, Color.white, TextAnchor.UpperLeft, FontStyle.Bold);
            UIKit.Stretch(_alarmHeader.rectTransform, 10, 150, 6, 190);
            var ack = UIKit.Button(alarms.transform, "ACK ALL", () => _pc.Alarms.AckAll(), 12, 22);
            UIKit.Place((RectTransform)ack.transform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-10, -5), new Vector2(110, 22));
            _alarmList = UIKit.Label(alarms.transform, "", 13, Color.white, TextAnchor.UpperLeft);
            _alarmList.horizontalOverflow = HorizontalWrapMode.Overflow;
            UIKit.Stretch(_alarmList.rectTransform, 10, 10, 32, 6);
        }

        void BuildBanner(Transform root)
        {
            _bannerBg = UIKit.Panel(root, "CriticalBanner", new Color(0.6f, 0.05f, 0.05f, 0.92f));
            UIKit.Place(_bannerBg.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -76), new Vector2(860, 46));
            _bannerText = UIKit.Label(_bannerBg.transform, "", 17, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            UIKit.Stretch(_bannerText.rectTransform, 10, 10, 2, 2);
            _banner = _bannerBg.gameObject;
            _banner.SetActive(false);
        }

        void ShowBanner(AlarmRecord a)
        {
            if (_banner == null) return;
            _bannerText.text = $"CRITICAL ALARM  [{a.time}]  {a.message}";
            _banner.SetActive(true);
            _bannerTimer = 7f;
        }

        // =====================================================================
        //  UPDATE
        // =====================================================================
        void Update()
        {
            if (_pc == null || _canvas == null) return;

#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            bool typing = EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null &&
                          EventSystem.current.currentSelectedGameObject.GetComponent<InputField>() != null;
            if (kb != null && !typing && kb.hKey.wasPressedThisFrame) _canvas.enabled = !_canvas.enabled;
            if (kb != null && !typing && kb.lKey.wasPressedThisFrame) WorldLabel.ShowAll = !WorldLabel.ShowAll;
#endif
            if (_bannerTimer > 0f)
            {
                _bannerTimer -= Time.unscaledDeltaTime;
                _bannerBg.color = new Color(0.6f, 0.05f, 0.05f, 0.65f + 0.3f * MatUtil.Blink(2f));
                if (_bannerTimer <= 0f) _banner.SetActive(false);
            }

            _refresh -= Time.unscaledDeltaTime;
            if (_refresh > 0f) return;
            _refresh = 0.2f;

            var s = _pc.State;
            if (s == null) return;
            UpdateTopBar(s);
            UpdateCards(s);
            UpdateControls(s);
            UpdateTrend();
            UpdateAlarms();
        }

        void UpdateTopBar(PlantSnapshot s)
        {
            _chips["CLOCK"].text = $"{s.ClockText()}  <size=12>{(_pc.paused ? "PAUSED" : _pc.simSpeed + "x")}</size>";
            _chips["WEATHER"].text = s.weather + (s.windOverride >= 0 ? "*" : "");
            bool live = _pc.mode == DataSourceMode.MqttLive;
            string mq = _mqtt != null && _mqtt.IsConnected ? "<color=#50E080>MQTT</color>" : "<color=#808890>MQTT</color>";
            _chips["SOURCE"].text = live ? (_pc.SecondsSinceLastSnapshot < 3f ? "<color=#50E080>SCADA LIVE</color>" : "<color=#FF5050>NO DATA</color>") : $"SIMULATOR  {mq}";
            _chips["GEN"].text = $"{s.kpi.totalGeneration:0} kW";
            _chips["LOAD"].text = $"{s.loads.totalServed:0} kW" + (s.loads.unserved > 1f ? $" <color=#FF5050>-{s.loads.unserved:0}</color>" : "");
            _chips["REN"].text = $"{s.kpi.renewableShareNow:0}% / {s.kpi.renewableShareToday:0}%";
            float f = s.substation.frequency;
            string fc = Mathf.Abs(f - 50f) > 0.5f ? "FF5050" : Mathf.Abs(f - 50f) > 0.2f ? "FFB020" : "FFFFFF";
            _chips["FREQ"].text = $"<color=#{fc}>{f:0.00} Hz</color>";
            _chips["FUEL"].text = $"{s.kpi.fuelUsedTodayL:0} L / {s.kpi.co2AvoidedKgToday / 1000f:0.0} t";
            int un = _pc.Alarms.UnackedCount;
            string worst = _pc.Alarms.WorstActiveSeverity;
            _chips["ALARMS"].text = un > 0 ? $"{un} NEW" : $"{_pc.Alarms.Active.Count} active";
            Color ac = worst == "Critical" ? new Color(0.55f, 0.08f, 0.08f) : worst == "Warning" ? new Color(0.5f, 0.33f, 0.05f) : UIKit.CardBg;
            if (un > 0 && worst == "Critical") ac *= 0.6f + 0.4f * MatUtil.Blink(1.5f);
            ac.a = 0.95f;
            _alarmChipBg.color = ac;
        }

        void UpdateCards(PlantSnapshot s)
        {
            foreach (var c in _cards)
            {
                int st = PlantText.Status(c.key, s);
                Color col = Palette.ForStatus(st);
                if (st == 2) col *= MatUtil.Blink(2f) > 0.5f ? 1f : 0.4f;
                col.a = 1f;
                c.lamp.color = col;
                c.body.text = CardText(c.key, s);
            }

            var sb = new StringBuilder();
            for (int i = 0; i < s.wind.turbines.Length && i < _pdmBars.Count; i++)
            {
                var t = s.wind.turbines[i];
                float p = Mathf.Clamp01(t.failureProb);
                var fill = _pdmBars[i].rectTransform;
                fill.anchorMax = new Vector2(Mathf.Max(0.01f, p), 1f);
                _pdmBars[i].color = p > 0.6f ? Palette.Crit : p > 0.3f ? Palette.Warn : Palette.Ok;
                string rul = t.rulHours >= 0f ? $"RUL ~{t.rulHours:0.0} h" : "RUL: stable";
                string col = Palette.Hex(_pdmBars[i].color);
                sb.Append($"{t.id}: <color=#{col}><b>{p * 100f:0}%</b></color> risk   vib {t.vibration:0.0} mm/s   {rul}\n");
            }
            _pdmText.text = sb.ToString().TrimEnd();
        }

        static string Col(int status) => Palette.Hex(Palette.ForStatus(status));

        string CardText(string key, PlantSnapshot s)
        {
            switch (key)
            {
                case PlantIds.SOLAR:
                {
                    var p = s.solar;
                    string inv = p.inverterOnline ? "ONLINE" : "<color=#FF5050>TRIPPED</color>";
                    return $"AC power <b>{p.acPower:0} kW</b>   curtailed {p.curtailed:0} kW\n" +
                           $"Irradiance {p.irradiance:0} W/m²   panel {p.panelTemp:0.0}°C\n" +
                           $"DC {p.dcVoltage:0} V / {p.dcPower:0} kW   inverter {inv} η {p.inverterEff:0.0}%";
                }
                case PlantIds.WIND:
                {
                    var w = s.wind;
                    var sb = new StringBuilder();
                    sb.Append($"Wind <b>{w.windSpeed:0.0} m/s</b> from {w.windDir:0}°   total <b>{w.totalPower:0} kW</b>\n");
                    foreach (var t in w.turbines)
                        sb.Append($"<color=#{Col(PlantText.TurbineStatus(t))}>{t.id} {t.state,-7}</color> {t.rpm,4:0.0} rpm {t.power,4:0} kW  vib {t.vibration:0.0}  {t.genTemp:0}°C\n");
                    return sb.ToString().TrimEnd();
                }
                case PlantIds.GEN:
                {
                    var g = s.generator;
                    string stc = g.state == "Running" ? "50E080" : g.state == "Fault" ? "FF5050" : g.state == "Starting" ? "FFB020" : "A0A8B0";
                    return $"<color=#{stc}><b>{g.state.ToUpper()}</b></color> ({g.mode})   power <b>{g.power:0} kW</b>\n" +
                           $"Fuel {g.fuelLevel:0.0}% ({g.fuelLevel / 100f * g.fuelTankL:0} L)   {g.fuelRateLph:0} L/h\n" +
                           $"Exhaust {g.exhaustTemp:0}°C   run hours {g.runHours:0}";
                }
                case PlantIds.BESS:
                {
                    var b = s.battery;
                    string stc = b.state == "Charging" ? "50E080" : b.state == "Discharging" ? "5AC0FF" : b.state == "Tripped" ? "FF5050" : "A0A8B0";
                    int bars = Mathf.RoundToInt(b.soc / 5f);
                    string gauge = new string('|', bars) + "<color=#33404A>" + new string('|', 20 - bars) + "</color>";
                    return $"SoC <b>{b.soc:0.0}%</b>  {gauge}\n" +
                           $"<color=#{stc}><b>{b.state.ToUpper()}</b></color> {Mathf.Abs(b.power):0} kW   cells {b.cellTemp:0.0}°C   {b.voltage:0} V";
                }
                case PlantIds.SUB:
                {
                    var u = s.substation;
                    string ld = u.loadPercent > 100f ? "FF5050" : u.loadPercent > 85f ? "FFB020" : "FFFFFF";
                    string oil = u.oilTemp > 95f ? "FF5050" : u.oilTemp > 85f ? "FFB020" : "FFFFFF";
                    var fs = new StringBuilder();
                    foreach (var f in s.loads.feeders)
                        fs.Append($"<color=#{Col(PlantText.Status(f.id, s))}>{f.id} {f.served:0}kW</color>  ");
                    return $"Load <color=#{ld}><b>{u.loadPercent:0}%</b></color> ({u.loadKVA:0} kVA)   {u.frequency:0.00} Hz   {u.busVoltageKV:0.00} kV\n" +
                           $"Oil <color=#{oil}>{u.oilTemp:0}°C</color>   hot-spot {u.hotSpotTemp:0}°C   aging x{u.agingFactor:0.00}\n" +
                           fs.ToString();
                }
            }
            return "";
        }

        void UpdateControls(PlantSnapshot s)
        {
            foreach (var kv in _speedBtns) UIKit.SetButton(kv.Value, !_pc.paused && Mathf.Approximately(_pc.simSpeed, kv.Key));
            UIKit.SetButton(_pauseBtn, _pc.paused, UIKit.Danger);
            foreach (var kv in _weatherBtns) UIKit.SetButton(kv.Value, s.weather == kv.Key);
            foreach (var kv in _windBtns) UIKit.SetButton(kv.Value, kv.Key < 0 ? s.windOverride < 0 : Mathf.Abs(s.windOverride - kv.Key) < 0.1f);
            UIKit.SetButton(_genAuto, s.generator.mode == "Auto");
            UIKit.SetButton(_genManual, s.generator.mode == "Manual");
            UIKit.SetButton(_emsBtn, s.emsAutoLoadManagement);
            UIKit.SetButtonText(_emsBtn, "Auto load mgmt: " + (s.emsAutoLoadManagement ? "ON" : "OFF"));
            UIKit.SetButton(_autoFocusBtn, _pc.autoFocusOnCritical);
            UIKit.SetButton(_tourBtn, _cam != null && _cam.autoOrbit);

            foreach (var kv in _breakers)
            {
                var b = s.Breaker(kv.Key);
                if (b == null) continue;
                kv.Value.state.text = b.closed ? "CLOSED" : b.tripped ? "TRIPPED" : "OPEN";
                ((Image)kv.Value.btn.targetGraphic).color = b.closed ? new Color(0.1f, 0.42f, 0.22f) : b.tripped ? new Color(0.55f + 0.25f * MatUtil.Blink(2f), 0.08f, 0.08f) : new Color(0.45f, 0.1f, 0.1f);
            }

            foreach (var kv in _faultBtns) UIKit.SetButton(kv.Value, s.HasFault(kv.Key), new Color(0.55f, 0.15f, 0.1f));

            foreach (var kv in _wiWeatherBtns) UIKit.SetButton(kv.Value, _wiWeather == kv.Key);
            foreach (var kv in _wiHorizonBtns) UIKit.SetButton(kv.Value, Mathf.Approximately(_wiHorizon, kv.Key));

            bool live = _pc.mode == DataSourceMode.MqttLive;
            UIKit.SetButton(_btnInternal, !live);
            UIKit.SetButton(_btnLive, live);
            if (_mqtt != null)
            {
                UIKit.SetButton(_btnPublish, _mqtt.publishTelemetry);
                UIKit.SetButtonText(_btnPublish, "Telemetry: " + (_mqtt.publishTelemetry ? "ON" : "OFF"));
                _mqttStatus.text = $"Status: <b>{_mqtt.Status}</b>\nMessages in {_mqtt.MessagesIn}  /  out {_mqtt.MessagesOut}" +
                                   (live ? $"\nLast snapshot {_pc.SecondsSinceLastSnapshot:0.0} s ago" : "");
            }
            else _mqttStatus.text = "MqttBridge component missing";
        }

        void UpdateTrend()
        {
            var tr = _pc.Trend;
            int n = tr.Count;
            if (n < 2) return;
            Fill(_sLoad, tr.load, tr, n);
            Fill(_sSolar, tr.solar, tr, n);
            Fill(_sWind, tr.wind, tr, n);
            Fill(_sGen, tr.gen, tr, n);
            Fill(_sBess, tr.bess, tr, n);
            _trend.Refresh();
        }

        void Fill(UILineChart.Series s, float[] src, TrendBuffer tr, int n)
        {
            for (int i = 0; i < n; i++) Buf[i] = tr.Get(src, i);
            _trend.SetData(s, Buf, n);
        }

        void UpdateAlarms()
        {
            var log = _pc.Alarms.Log;
            _alarmHeader.text = $"ALARMS & EVENTS    <color=#FF5050>{CountActive("Critical")} critical</color>   <color=#FFB020>{CountActive("Warning")} warning</color>   <color=#A0A8B0>{_pc.Alarms.UnackedCount} unacknowledged</color>";
            var sb = new StringBuilder();
            int lines = 0;
            foreach (var a in log)
            {
                if (lines++ >= 9) break;
                string c = a.severity == "Critical" ? "FF5555" : a.severity == "Warning" ? "FFB52E" : "8FB8D8";
                string mark = a.acked ? "  " : "! ";
                string tag = a.severity == "Critical" ? "CRIT" : a.severity == "Warning" ? "WARN" : "INFO";
                sb.Append($"<color=#{c}>{mark}[{a.time}] {tag}  {a.unit,-5}  {a.message}</color>\n");
            }
            _alarmList.text = sb.ToString();
        }

        int CountActive(string sev)
        {
            int n = 0;
            foreach (var a in _pc.Alarms.Active.Values) if (a.severity == sev) n++;
            return n;
        }
    }
}
