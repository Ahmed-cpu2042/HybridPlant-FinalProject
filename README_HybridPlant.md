# Hybrid Power Plant / Smart Microgrid — Digital Twin (Unity 6)

A 3D digital twin of a hybrid plant: **Solar PV 800 kWp**, **3 × 300 kW wind turbines**, a **600 kW diesel/gas backup generator**, a **1.5 MWh / 500 kW BESS**, and an **11 kV substation** (1000 kVA transformer, main busbar, 8 breakers, 3 feeders: residential, industrial, hospital).
The process model, EMS, protection, alarms, AI predictive maintenance and the What-If engine run live. Data can come from the built-in simulator or from an external **Python SCADA simulator over MQTT**.

## نبذة سريعة بالعربي
- افتح المشروع في Unity 6.3، وافتح المشهد `Assets/HybridPlant/Scenes/HybridPlant.unity`، ثم اضغط **Play**. المحطة تشتغل لوحدها بالمحاكي الداخلي.
- لتشغيل نظام SCADA الخارجي: شغّل `Tools/scada_simulator/run_demo.bat`. يفتح نافذتين، واحدة للـ MQTT broker وواحدة لمحاكي Python. بعدها من Unity افتح تبويب **MQTT** واضغط **MQTT live (SCADA)**.
- تبويب **FAULTS**: حقن أعطال (فصل توربين، تآكل رولمان، عطل تبريد المحول...) وسيناريوهات جاهزة للعرض.
- تبويب **WHAT-IF**: مثلاً "لو زودنا حمل المصنع 40% بالليل، المحول هيفصل؟". يجري محاكاة 24 ساعة في أقل من ثانية ويعرض النتيجة.
- لوحة **AI PREDICTIVE MAINTENANCE**: نموذج ML متدرب بسكريبت Python. ينبّه لعطل علبة التروس قبل حد ISO بحوالي ساعة ونص، ويحسب العمر المتبقي (RUL).

---

## 1. Architecture

```
 ┌──────────────────────────┐   hybridplant/state (1 Hz)  ┌──────────────────────────────┐
 │ Python SCADA simulator   │ ──────────────────────────▶ │ Unity Digital Twin           │
 │ Tools/scada_simulator    │   hybridplant/events        │  PlantController (model/EMS) │
 │  plant_model.py (1:1 C#) │ ◀────────────────────────── │  3D views, HUD, alarms       │
 │  SQLite history          │   hybridplant/cmd           │  AI PdM, What-If engine      │
 └────────────┬─────────────┘                             └──────────────┬───────────────┘
              │            ┌──────────────────────────┐                  │
              └──────────▶ │ MQTT broker :1883        │ ◀────────────────┘
                           │ mini_broker.py /         │ ──▶ Node-RED / Grafana / Power BI
                           │ Mosquitto / HiveMQ       │     (per-unit topics, KPIs)
                           └──────────────────────────┘
```

Data source modes (MQTT tab):
- **Internal simulator**: Unity runs the plant model itself (works offline). It can also publish all telemetry to MQTT for dashboards and databases.
- **MQTT live (SCADA)**: Unity mirrors the external Python simulator. Every operator action (breakers, generator, faults, speed) is sent back as a command.
  Switching back to internal mode continues seamlessly from the last live snapshot.

## 2. Running it

### Unity
1. Open the project in **Unity 6000.3** (URP).
2. Open `Assets/HybridPlant/Scenes/HybridPlant.unity` and press **Play**.
   If the scene is missing, rebuild it from the menu **Hybrid Plant ▸ Build Scene**. It is generated procedurally.

### External SCADA over MQTT (Python 3.8+, standard library only)
```powershell
cd Tools\scada_simulator
python mini_broker.py                       # terminal 1: local MQTT broker on :1883
python scada_simulator.py                   # terminal 2: SCADA process simulator
```
Or double-click `Tools/scada_simulator/run_demo.bat`. Then in Unity go to **MQTT tab ▸ MQTT live (SCADA)**. The top bar shows `SCADA LIVE`.
Mosquitto or HiveMQ work the same way: set the host and port in the MQTT tab and on the simulator command line (`--host --port --user --password`).

Simulator options: `--speed 60` (sim-seconds per real second), `--start-hour 9`, `--weather Clear|Cloudy|Storm`,
`--db scada_history.sqlite` (telemetry every sim-minute plus every event; `--db ""` disables it), `--offline`.
Console commands while it runs: `fault WT2_TRIP`, `breaker CB-F2 open`, `gen start`, `time 21`, `wind 6`, `soc 30`, `load 40 18 6`, `weather Storm`, `clear`, `reset`, `speed 300`, `pause`, `status`, `help`.

## 3. Controls
| Input | Action |
|---|---|
| Left-drag / right-drag | Orbit camera |
| Middle-drag, WASD | Pan · Q/E rotate |
| Mouse wheel | Zoom |
| Click a unit | Focus camera on it |
| Click a breaker lamp | Open or close the breaker |
| 1–8 | Focus Solar, Wind, Generator, BESS, Substation, F1, F2, F3 |
| 0 | Overview · **T** auto-orbit · **H** hide HUD · **L** labels |

HUD: top KPI bar · left unit cards and AI PdM bars · right tabs **CONTROL / BREAKERS / FAULTS / WHAT-IF / MQTT** · bottom live trend (4 h) and alarm list.
A critical alarm shows a red banner and the camera flies to the affected unit (can be turned off in the CONTROL tab).

## 4. Demo scenarios
1. **Energy flow**: glowing lines show the live direction and size of power flow from PV, wind, generator and BESS through the busbar and transformer to each feeder.
2. **Night + calm + WT-2 trip** (FAULTS ▸ Scenarios): 21:00, wind 6 m/s, SoC 28%, then WT-2 trips. The camera zooms to WT-2 and the rotor brakes. The BESS picks up the deficit and the generator auto-starts (60 s start, then it synchronises).
3. **Evening peak overload**: +80% industrial load from 18:00 to 23:00 plus a transformer cooling failure. Oil temperature rises, then alarm. The EMS sheds F2 then F1 (never the hospital F3). It restores them once margins return.
4. **AI predictive maintenance**: FAULTS ▸ "Gearbox bearing wear WT-1". The AI flags the risk about 1 h after onset, ~1.5 h before the ISO 10816 zone C limit (4.5 mm/s) and ~3.5 h before the protection trip (11 mm/s). It also shows the remaining useful life.
5. **What-If**: WHAT-IF tab, e.g. +40% load from 18:00 to 06:00. The tool simulates 24 h with and without the change from the current state and reports pass/fail. It checks transformer overload and trip, minimum SoC, generator hours and fuel, unserved energy, load shedding and renewable share.
6. Faults: transformer cooling, PV inverter trip, BESS thermal runaway (BMS trip opens CB-BESS), generator fail-to-start (UFLS protects the grid). **CLEAR ALL FAULTS** simulates "maintenance done".

## 5. MQTT interface (base topic `hybridplant`)
| Topic | Direction | Payload |
|---|---|---|
| `hybridplant/state` | SCADA → twin | full snapshot (JSON, `PlantSnapshot`), 1 Hz |
| `hybridplant/solar` `wind` `generator` `bess` `substation` `loads` `kpi` | publisher → dashboards | per-unit JSON |
| `hybridplant/events` | publisher → all | `{"day":1,"timeOfDay":21.5,"severity":"Critical","unit":"WT-2","message":"..."}` |
| `hybridplant/cmd` | twin / Node-RED → SCADA | command JSON (below) |
| `hybridplant/sim` | SCADA → all (retained) | `{"speed":60,"paused":false}` |

Commands: `{"cmd":"breaker","target":"CB-F2","value":"open"}` ·
`{"cmd":"generator","target":"START|STOP|AUTO|MANUAL"}` · `{"cmd":"fault","target":"WT2_TRIP"}` ·
`{"cmd":"clear_faults"}` · `{"cmd":"reset_trips"}` · `{"cmd":"refuel"}` · `{"cmd":"weather","target":"Storm"}` ·
`{"cmd":"time","number":21}` · `{"cmd":"wind","number":6}` (−1 = auto) · `{"cmd":"soc","number":30}` ·
`{"cmd":"extra_load","number":40,"number2":18,"number3":6}` · `{"cmd":"ems","value":"on|off"}` ·
`{"cmd":"restore_feeders"}` · `{"cmd":"speed","number":300}` · `{"cmd":"pause","value":"on|off"}`
Breakers: `CB-PV CB-WT CB-GEN CB-BESS CB-TR CB-F1 CB-F2 CB-F3`. Faults: `WT2_TRIP WT1_BEARING TR_COOLING PV_INVERTER BESS_THERMAL GEN_FAILSTART`.

## 6. Engineering model (summary)
- **PV**: clear-sky irradiance with cloud noise, a NOCT-style cell temperature, −0.38 %/°C, and a part-load inverter efficiency curve with curtailment.
- **Wind**: cut-in 3 m/s, rated 12 m/s, cut-out 25 m/s (storm cut-out and restart). Rotor rpm, pitch and yaw to the wind direction. Gearbox vibration and generator temperature, both driven by hidden wear.
- **Generator**: Auto/Manual mode, 60 s start, minimum load 30 %, cycle-charging of the BESS, cooldown, fuel use 6 + 0.24·P L/h, exhaust temperature.
- **BESS**: SoC with 96 % one-way efficiency, SoC-tapered charge/discharge limits, cell temperature and a BMS trip at 55 °C.
- **Transformer**: IEEE C57.91 top-oil and hot-spot temperatures with an aging factor. Trips on oil > 110 °C or > 120 % load for 5 min.
- **Frequency**: inertial dip on generation loss and droop on unserved load. **UFLS** at 49.2 Hz. **EMS** overload relief at oil > 95 °C or > 105 % load (90 s when > 115 %). Feeder restore needs 10 min of margin.
- **Dispatch**: renewables, then generator, then BESS, then curtailment. The hospital feeder F3 is never shed.

## 7. AI predictive maintenance
`Tools/scada_simulator/train_pdm_model.py` (about 1 min, no external packages) works in four steps:
1. It generates run-to-failure episodes with the plant model: random wind, weather and start time, with a bearing fault injected on WT‑1. Healthy WT‑2 and WT‑3 run alongside.
2. It fits a **normal behaviour model** on healthy data: vibration vs rpm (R² 0.95) and temperature rise vs expected power (R² 0.95).
3. It trains a class-calibrated **logistic regression**, monotonic so risk never drops when a deviation grows. The features are vibration excess, its 1‑h trend and temperature excess. The label is "reaches ISO zone D (7.1 mm/s) or trips within 6 h". Censored samples are removed.
4. It writes `Assets/StreamingAssets/pdm_model.json`, which the twin loads at start.

Latest training: accuracy 92.1 %, precision 100 %, recall 56 % (held-out episodes). Healthy turbines stay below 45 % risk (median 9 %). The temperature weight came out as 0 because once vibration is normalised, temperature adds no extra information.
**RUL** uses a degradation-path model: sqrt(vibration excess) grows linearly with wear and is extrapolated to the trip limit. In the demo it predicted 3.2 h remaining when 3.3 h were actually left.

## 8. File map
```
Assets/HybridPlant/
  Scripts/Model/    PlantData.cs (snapshot/commands)  PlantModel.cs (physics+EMS+protection)
                    WhatIfEngine.cs  PredictiveMaintenance.cs  AlarmManager.cs
  Scripts/Mqtt/     MiniMqttClient.cs (MQTT 3.1.1, no DLLs)  MqttBridge.cs
  Scripts/Runtime/  PlantController.cs (data source, commands, trend buffer)
  Scripts/Visual/   unit views, energy-flow lines, environment (sun/clouds/rain), camera rig, labels
  Scripts/UI/       PlantHUD.cs  UIKit.cs  UILineChart.cs
  Editor/           HybridPlantBuilder.cs  (menu: Hybrid Plant ▸ Build Scene)
Assets/StreamingAssets/pdm_model.json      trained PdM model
Tools/scada_simulator/
  plant_model.py  scada_simulator.py  mqtt_lite.py  mini_broker.py  train_pdm_model.py  run_demo.bat
```

## 9. Troubleshooting
- **MQTT tab says "Error: … refused"**: the broker is not running. Start `python mini_broker.py` or Mosquitto, then press CONNECT.
- **Twin frozen in live mode**: the Python simulator stopped. Check its window, or switch back to *Internal simulator*.
- **Errors after editing scripts during Play**: stop Play and press Play again (domain reload).
- **Changed `plant_model.py` physics**: keep it in sync with `PlantModel.cs`. They are 1:1 ports, so the twin and the SCADA agree.
