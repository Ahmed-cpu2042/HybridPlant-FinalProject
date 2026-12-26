"""
Hybrid Power Plant - external SCADA simulator.

Runs the plant process model (plant_model.py) in real time x speed and
publishes it over MQTT for the Unity Digital Twin, Node-RED dashboards and
the database. Operator commands come back on  <base>/cmd.

    python mini_broker.py                       # 1) local broker (or Mosquitto / HiveMQ)
    python scada_simulator.py                   # 2) this simulator
    Unity > MQTT tab > "MQTT live (SCADA)"      # 3) the twin mirrors this process

Topics (base = hybridplant):
    base/state       full snapshot JSON (Unity PlantSnapshot)        1 Hz
    base/solar|wind|generator|bess|substation|loads|kpi  per unit    1 Hz
    base/events      alarms / EMS actions (as they happen)
    base/cmd         commands  {"cmd":"breaker","target":"CB-F2","value":"open"}
    base/sim         simulator status (speed, paused)               retained

Type  help  in the console for interactive commands (fault injection, etc).
"""
import argparse
import json
import math
import os
import queue
import sqlite3
import sys
import threading
import time
import uuid

from plant_model import PlantModel
from mqtt_lite import MqttLite

UNIT_TOPICS = {"solar": "solar", "wind": "wind", "generator": "generator", "bess": "battery",
               "substation": "substation", "loads": "loads", "kpi": "kpi"}


def rounded(o):
    if isinstance(o, float):
        if math.isnan(o) or math.isinf(o):
            return 0.0
        return round(o, 4)
    if isinstance(o, dict):
        return {k: rounded(v) for k, v in o.items()}
    if isinstance(o, list):
        return [rounded(v) for v in o]
    return o


def to_json(o):
    return json.dumps(rounded(o), separators=(",", ":"))


def clock(S):
    h = int(S["timeOfDay"])
    m = int((S["timeOfDay"] - h) * 60)
    return f"Day {S['day']} {h:02d}:{m:02d}"


class History:
    """Optional SQLite history (telemetry every sim-minute + all events)."""

    def __init__(self, path):
        self.db = sqlite3.connect(path, check_same_thread=False)
        self.db.executescript("""
            CREATE TABLE IF NOT EXISTS telemetry (
                wall_time REAL, sim_seconds REAL, day INTEGER, time_of_day REAL, weather TEXT,
                pv_kw REAL, wind_kw REAL, gen_kw REAL, bess_kw REAL, soc REAL, load_kw REAL, unserved_kw REAL,
                frequency REAL, tr_load_pct REAL, tr_oil_c REAL, fuel_pct REAL, renewable_share REAL,
                wt1_vib REAL, wt2_vib REAL, wt3_vib REAL, wt1_gen_temp REAL, ambient REAL);
            CREATE TABLE IF NOT EXISTS events (
                wall_time REAL, day INTEGER, time_of_day REAL, severity TEXT, unit TEXT, message TEXT);
        """)
        self.last_minute = -1

    def record(self, S):
        minute = int(S["simSeconds"] // 60)
        if minute == self.last_minute:
            return
        self.last_minute = minute
        f, tb = S["flow"], S["wind"]["turbines"]
        self.db.execute("INSERT INTO telemetry VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)", (
            time.time(), S["simSeconds"], S["day"], S["timeOfDay"], S["weather"],
            f["pvToBus"], f["windToBus"], f["genToBus"], f["bessToBus"], S["battery"]["soc"],
            S["loads"]["totalServed"], S["loads"]["unserved"], S["substation"]["frequency"],
            S["substation"]["loadPercent"], S["substation"]["oilTemp"], S["generator"]["fuelLevel"],
            S["kpi"]["renewableShareNow"], tb[0]["vibration"], tb[1]["vibration"], tb[2]["vibration"],
            tb[0]["genTemp"], S["ambientTemp"]))

    def event(self, e):
        self.db.execute("INSERT INTO events VALUES (?,?,?,?,?,?)",
                        (time.time(), e["day"], e["timeOfDay"], e["severity"], e["unit"], e["message"]))

    def commit(self):
        self.db.commit()


HELP = """
Commands (also accepted as JSON on <base>/cmd):
  fault <CODE>              WT2_TRIP | WT1_BEARING | TR_COOLING | PV_INVERTER | BESS_THERMAL | GEN_FAILSTART
  clear                     clear all faults (maintenance done) + reset trips
  reset                     reset & reclose tripped breakers
  breaker <ID> open|close   CB-PV CB-WT CB-GEN CB-BESS CB-TR CB-F1 CB-F2 CB-F3
  gen start|stop|auto|manual
  refuel
  weather Clear|Cloudy|Storm
  time <hour>               jump to time of day (0-24)
  wind <m/s> | wind auto
  soc <percent>             (demo) set battery SoC
  load <pct> [start end]    connect extra load, e.g.  load 40 18 6
  ems on|off                automatic load management
  restore                   restore shed feeders
  speed <x> | pause | resume
  status | quit
"""


def parse_console(line):
    p = line.strip().split()
    if not p:
        return None
    c, a = p[0].lower(), p[1:]
    num = lambda i, d=0.0: float(a[i]) if len(a) > i else d
    if c == "fault" and a:
        return {"cmd": "fault", "target": a[0].upper()}
    if c == "clear":
        return {"cmd": "clear_faults"}
    if c == "reset":
        return {"cmd": "reset_trips"}
    if c == "breaker" and len(a) >= 2:
        return {"cmd": "breaker", "target": a[0].upper(), "value": a[1].lower()}
    if c in ("gen", "generator") and a:
        return {"cmd": "generator", "target": a[0].upper()}
    if c == "refuel":
        return {"cmd": "refuel"}
    if c == "weather" and a:
        return {"cmd": "weather", "target": a[0].capitalize()}
    if c == "time" and a:
        return {"cmd": "time", "number": num(0)}
    if c == "wind" and a:
        return {"cmd": "wind", "number": -1.0 if a[0].lower() == "auto" else num(0)}
    if c == "soc" and a:
        return {"cmd": "soc", "number": num(0)}
    if c == "load" and a:
        return {"cmd": "extra_load", "number": num(0), "number2": num(1, 18), "number3": num(2, 6)}
    if c == "ems" and a:
        return {"cmd": "ems", "value": a[0].lower()}
    if c == "restore":
        return {"cmd": "restore_feeders"}
    if c == "speed" and a:
        return {"cmd": "speed", "number": num(0)}
    if c == "pause":
        return {"cmd": "pause", "value": "on"}
    if c == "resume":
        return {"cmd": "pause", "value": "off"}
    if c in ("status", "quit", "exit", "help", "?"):
        return {"cmd": c}
    print("  unknown command - type help")
    return None


class Simulator:
    def __init__(self, args):
        self.a = args
        self.base = args.base.rstrip("/")
        self.model = PlantModel()
        S = self.model.S
        S["source"] = "Python-SCADA"
        S["weather"] = args.weather
        self.model.set_time_of_day(args.start_hour - 2)
        self.model.advance(7200)  # 2 h warm-up -> realistic thermal states
        self.model.events.clear()
        self.speed = args.speed
        self.paused = False
        self.cmds = queue.Queue()
        self.running = True
        self.mqtt = None
        self.hist = History(args.db) if args.db else None
        self.published = 0

    # ---------------------------------------------------------------- mqtt
    def connect(self):
        if self.a.offline:
            print("[sim] offline mode - no MQTT")
            return
        cid = "scada-sim-" + uuid.uuid4().hex[:6]
        self.mqtt = MqttLite(cid, on_message=self.on_message)
        while self.running:
            try:
                self.mqtt.connect(self.a.host, self.a.port, self.a.user, self.a.password)
                self.mqtt.subscribe(self.base + "/cmd")
                print(f"[sim] connected to MQTT broker {self.a.host}:{self.a.port} as {cid}")
                self.publish_sim_status()
                return
            except OSError as e:
                print(f"[sim] broker {self.a.host}:{self.a.port} not reachable ({e}) - retrying in 3 s "
                      f"(start it with: python mini_broker.py)")
                time.sleep(3)

    def on_message(self, topic, payload):
        try:
            c = json.loads(payload.decode("utf-8"))
            if isinstance(c, dict) and c.get("cmd"):
                self.cmds.put(c)
        except ValueError:
            print(f"[sim] ignored non-JSON message on {topic}")

    def pub(self, topic, obj, retain=False):
        if self.mqtt and self.mqtt.connected:
            self.mqtt.publish(f"{self.base}/{topic}", obj if isinstance(obj, str) else to_json(obj), retain)
            self.published += 1

    def publish_sim_status(self):
        self.pub("sim", {"speed": self.speed, "paused": self.paused, "source": "Python-SCADA"}, retain=True)

    def publish_state(self):
        S = self.model.S
        self.pub("state", S)
        for topic, key in UNIT_TOPICS.items():
            self.pub(topic, S[key])

    # ---------------------------------------------------------------- commands
    def handle(self, c):
        cmd = c.get("cmd")
        if cmd == "speed":
            self.speed = max(0.0, min(3600.0, float(c.get("number") or 1)))
            self.paused = False
            print(f"[sim] speed {self.speed:g}x")
            self.publish_sim_status()
        elif cmd == "pause":
            v = (c.get("value") or "toggle").lower()
            self.paused = (not self.paused) if v == "toggle" else v in ("on", "true")
            print(f"[sim] {'PAUSED' if self.paused else 'running'}")
            self.publish_sim_status()
        elif cmd == "status":
            self.print_status()
        elif cmd in ("help", "?"):
            print(HELP)
        elif cmd in ("quit", "exit"):
            self.running = False
        else:
            who = c.get("origin") or "console"
            print(f"[cmd] {who}: {cmd} {c.get('target') or ''} {c.get('value') or ''} {c.get('number') or ''}".rstrip())
            self.model.apply(c)

    def console(self):
        print("[sim] type 'help' for commands")
        for line in sys.stdin:
            c = parse_console(line)
            if c:
                c.setdefault("origin", "console")
                self.cmds.put(c)
            if not self.running:
                break

    # ---------------------------------------------------------------- output
    def print_status(self):
        S = self.model.S
        f, g, b, sub = S["flow"], S["generator"], S["battery"], S["substation"]
        wt = " ".join(f"{t['id'][-1]}:{t['state'][:3]}" for t in S["wind"]["turbines"])
        shed = [x["id"] for x in S["loads"]["feeders"] if x["shed"]]
        print(f"{clock(S)} {S['weather']:<6} | PV {f['pvToBus']:5.0f} | Wind {f['windToBus']:4.0f} ({S['wind']['windSpeed']:4.1f} m/s {wt})"
              f" | Gen {g['state'][:4]} {f['genToBus']:4.0f} fuel {g['fuelLevel']:4.1f}% | BESS {b['soc']:4.1f}% {f['bessToBus']:+5.0f}"
              f" | Load {S['loads']['totalServed']:5.0f} | {sub['frequency']:5.2f} Hz | TR {sub['loadPercent']:4.0f}% {sub['oilTemp']:4.0f}C"
              + (f" | SHED {','.join(shed)}" if shed else "")
              + (f" | FAULTS {','.join(S['activeFaults'])}" if S["activeFaults"] else ""))

    # ---------------------------------------------------------------- main loop
    def run(self):
        self.connect()
        if self.a.console:
            threading.Thread(target=self.console, daemon=True).start()
        last = time.monotonic()
        next_pub = last
        next_print = last
        next_commit = last + 5
        while self.running:
            now = time.monotonic()
            dt = min(now - last, 0.5)
            last = now

            while not self.cmds.empty():
                self.handle(self.cmds.get())

            if not self.paused:
                self.model.advance(dt * self.speed)

            for e in self.model.events:
                tag = {"Critical": "!!", "Warning": " !"}.get(e["severity"], "  ")
                h = int(e["timeOfDay"]); m = int((e["timeOfDay"] - h) * 60)
                print(f"{tag} [{h:02d}:{m:02d}] {e['unit']:<5} {e['message']}")
                self.pub("events", e)
                if self.hist:
                    self.hist.event(e)
            self.model.events.clear()

            if now >= next_pub:
                next_pub = now + self.a.interval
                self.publish_state()
                if self.hist:
                    self.hist.record(self.model.S)
            if now >= next_print:
                next_print = now + self.a.print_every
                self.print_status()
            if self.hist and now >= next_commit:
                next_commit = now + 5
                self.hist.commit()
            if self.mqtt and not self.mqtt.connected and not self.a.offline and self.running:
                print("[sim] MQTT connection lost - reconnecting")
                self.connect()
            time.sleep(0.05)

        if self.hist:
            self.hist.commit()
        if self.mqtt:
            self.mqtt.disconnect()
        print("[sim] stopped")


def main():
    ap = argparse.ArgumentParser(description="Hybrid Power Plant SCADA simulator (MQTT)")
    ap.add_argument("--host", default="127.0.0.1", help="MQTT broker host")
    ap.add_argument("--port", type=int, default=1883)
    ap.add_argument("--user", default=None)
    ap.add_argument("--password", default=None)
    ap.add_argument("--base", default="hybridplant", help="base topic")
    ap.add_argument("--speed", type=float, default=60.0, help="simulated seconds per real second")
    ap.add_argument("--start-hour", type=float, default=9.0)
    ap.add_argument("--weather", default="Clear", choices=["Clear", "Cloudy", "Storm"])
    ap.add_argument("--interval", type=float, default=1.0, help="telemetry publish interval (real s)")
    ap.add_argument("--print-every", type=float, default=5.0, help="console status interval (real s)")
    ap.add_argument("--db", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "scada_history.sqlite"),
                    help="SQLite history file ('' to disable)")
    ap.add_argument("--offline", action="store_true", help="run without MQTT (console only)")
    ap.add_argument("--no-console", dest="console", action="store_false", help="disable interactive stdin commands")
    args = ap.parse_args()
    sim = Simulator(args)
    try:
        sim.run()
    except KeyboardInterrupt:
        sim.running = False
        if sim.hist:
            sim.hist.commit()
        print("\n[sim] stopped")


if __name__ == "__main__":
    main()
