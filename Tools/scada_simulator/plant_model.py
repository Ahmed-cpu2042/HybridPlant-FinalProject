"""
Hybrid Power Plant / Smart Microgrid - SCADA process model (Python port).

1:1 port of Assets/HybridPlant/Scripts/Model/PlantModel.cs so that the
external SCADA simulator and the Unity Digital Twin behave identically.
The snapshot is a plain dict whose keys match the C# PlantSnapshot fields,
so it can be sent as JSON on MQTT topic  hybridplant/state  and parsed by
Unity's JsonUtility.
"""
import copy
import math

# ----------------------------------------------------------------- ids
CB_PV, CB_WIND, CB_GEN, CB_BESS, CB_TR = "CB-PV", "CB-WT", "CB-GEN", "CB-BESS", "CB-TR"
CB_F1, CB_F2, CB_F3 = "CB-F1", "CB-F2", "CB-F3"
F1, F2, F3 = "F1", "F2", "F3"
SOLAR, WIND, GEN, BESS, SUB = "SOLAR", "WIND", "GEN", "BESS", "SUB"

FAULT_WT_TRIP = "WT2_TRIP"
FAULT_WT_BEARING = "WT1_BEARING"
FAULT_TR_COOLING = "TR_COOLING"
FAULT_PV_INVERTER = "PV_INVERTER"
FAULT_BESS_THERMAL = "BESS_THERMAL"
FAULT_GEN_FAILSTART = "GEN_FAILSTART"

VIB_TRIP = 11.0
OIL_TRIP = 110.0
OIL_SHED = 95.0
OVERLOAD_TRIP_K = 1.2
BESS_TRIP_TEMP = 55.0
UF_THRESHOLD = 49.2
GEN_START_S = 60.0
GEN_COOLDOWN_S = 180.0
MAX_STEP = 5.0

SHED_ORDER = (F2, F1)        # never shed F3 (hospital)
RESTORE_ORDER = (F1, F2)


# ----------------------------------------------------------------- math helpers (Unity Mathf equivalents)
def clamp(v, lo, hi):
    return lo if v < lo else hi if v > hi else v


def clamp01(v):
    return clamp(v, 0.0, 1.0)


def lerp(a, b, t):
    return a + (b - a) * clamp01(t)


def inverse_lerp(a, b, v):
    return clamp01((v - a) / (b - a)) if a != b else 0.0


def smoothstep(a, b, t):
    t = clamp01(t)
    t = -2.0 * t * t * t + 3.0 * t * t
    return b * t + a * (1.0 - t)


def lag(dt, tau):
    return 1.0 - math.exp(-dt / max(0.001, tau))


def _hash(i, j):
    h = (i * 374761393 + j * 668265263) & 0xFFFFFFFF
    h = ((h ^ (h >> 13)) * 1274126177) & 0xFFFFFFFF
    return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0


def _fade(t):
    return t * t * t * (t * (t * 6.0 - 15.0) + 10.0)


def perlin01(x, y):
    """Smooth 2D value noise in [0,1] (stand-in for Mathf.PerlinNoise)."""
    xi, yi = math.floor(x), math.floor(y)
    xf, yf = x - xi, y - yi
    a, b = _hash(xi, yi), _hash(xi + 1, yi)
    c, d = _hash(xi, yi + 1), _hash(xi + 1, yi + 1)
    u, v = _fade(xf), _fade(yf)
    return (a + (b - a) * u) * (1 - v) + (c + (d - c) * u) * v


def hour_diff(a, b):
    d = a - b
    while d > 12:
        d -= 24
    while d < -12:
        d += 24
    return d


def gauss(t, mu, sigma):
    d = hour_diff(t, mu)
    return math.exp(-0.5 * d * d / (sigma * sigma))


def window(t, start, end, ramp):
    up = smoothstep(0, 1, inverse_lerp(start - ramp * 0.5, start + ramp * 0.5, t))
    down = smoothstep(0, 1, inverse_lerp(end - ramp * 0.5, end + ramp * 0.5, t))
    return up * (1 - down)


def in_window(t, start, end):
    if abs(start - end) < 1e-6:
        return True
    return (start <= t < end) if start < end else (t >= start or t < end)


def feeder_base_demand(fid, t):
    if fid == F1:
        return 100 + 90 * gauss(t, 7.5, 1.3) + 230 * gauss(t, 20, 2.2) + 40 * gauss(t, 13, 3)
    if fid == F2:
        return 100 + 180 * window(t, 8, 17, 1)
    if fid == F3:
        return 80 + 130 * window(t, 8, 18, 1.5) + 30 * gauss(t, 20, 2)
    return 0.0


def wind_power_curve(v):
    vci, vr, vco = 3.0, 12.0, 25.0
    if v < vci or v >= vco:
        return 0.0
    if v >= vr:
        return 1.0
    return (v ** 3 - vci ** 3) / (vr ** 3 - vci ** 3)


# ----------------------------------------------------------------- snapshot
def _turbine(tid):
    return {"id": tid, "ratedKW": 300.0, "state": "Running", "windSpeed": 0.0, "rpm": 0.0, "power": 0.0,
            "vibration": 1.0, "genTemp": 40.0, "degradation": 0.0, "pitch": 0.0, "failureProb": 0.0, "rulHours": -1.0}


def default_snapshot():
    return {
        "source": "Python-SCADA",
        "simSeconds": 8 * 3600.0, "day": 1, "timeOfDay": 8.0, "weather": "Clear", "windOverride": -1.0,
        "ambientTemp": 25.0, "emsAutoLoadManagement": True,
        "solar": {"ratedKWp": 800.0, "irradiance": 0.0, "panelTemp": 25.0, "dcVoltage": 0.0, "dcPower": 0.0,
                  "inverterEff": 0.0, "availablePower": 0.0, "acPower": 0.0, "curtailed": 0.0, "inverterOnline": True},
        "wind": {"windSpeed": 0.0, "windDir": 300.0, "availablePower": 0.0, "totalPower": 0.0, "curtailed": 0.0,
                 "turbines": [_turbine("WT-1"), _turbine("WT-2"), _turbine("WT-3")]},
        "generator": {"ratedKW": 600.0, "state": "Standby", "mode": "Auto", "power": 0.0, "fuelLevel": 80.0,
                      "fuelTankL": 3000.0, "fuelRateLph": 0.0, "exhaustTemp": 30.0, "runHours": 1240.0,
                      "stateTimer": 0.0, "stopConditionTimer": 0.0},
        "battery": {"capacityKWh": 1500.0, "maxPowerKW": 500.0, "soc": 65.0, "power": 0.0, "state": "Idle",
                    "cellTemp": 25.0, "voltage": 790.0, "bmsTrip": False},
        "substation": {"ratingKVA": 1000.0, "powerFactor": 0.92, "loadKVA": 0.0, "loadPercent": 0.0, "oilTemp": 45.0,
                       "hotSpotTemp": 55.0, "agingFactor": 1.0, "frequency": 50.0, "busVoltageKV": 11.0,
                       "transformerOnline": True, "overloadTimer": 0.0, "freqTransient": 0.0,
                       "breakers": [
                           {"id": CB_PV, "name": "Solar PV", "closed": True, "tripped": False},
                           {"id": CB_WIND, "name": "Wind Farm", "closed": True, "tripped": False},
                           {"id": CB_GEN, "name": "Generator", "closed": True, "tripped": False},
                           {"id": CB_BESS, "name": "Battery (BESS)", "closed": True, "tripped": False},
                           {"id": CB_TR, "name": "Main Transformer", "closed": True, "tripped": False},
                           {"id": CB_F1, "name": "F1 Residential", "closed": True, "tripped": False},
                           {"id": CB_F2, "name": "F2 Industrial", "closed": True, "tripped": False},
                           {"id": CB_F3, "name": "F3 Hospital", "closed": True, "tripped": False},
                       ]},
        "loads": {"feeders": [
            {"id": F1, "name": "Residential", "critical": False, "demand": 0.0, "served": 0.0, "energized": True, "shed": False, "shedTimer": 0.0},
            {"id": F2, "name": "Industrial", "critical": False, "demand": 0.0, "served": 0.0, "energized": True, "shed": False, "shedTimer": 0.0},
            {"id": F3, "name": "Hospital", "critical": True, "demand": 0.0, "served": 0.0, "energized": True, "shed": False, "shedTimer": 0.0},
        ], "totalDemand": 0.0, "totalServed": 0.0, "unserved": 0.0,
            "extraLoadPct": 0.0, "extraStartHour": 18.0, "extraEndHour": 6.0, "extraActive": False},
        "flow": {"pvToBus": 0.0, "windToBus": 0.0, "genToBus": 0.0, "bessToBus": 0.0, "busToTransformer": 0.0,
                 "f1": 0.0, "f2": 0.0, "f3": 0.0},
        "kpi": _new_kpi(),
        "ems": {"ufTimer": 0.0, "shedCooldown": 0.0, "overloadMgmtTimer": 0.0, "restoreTimer": 0.0, "lastUnmet": 0.0, "lastAction": ""},
        "activeFaults": [],
    }


def _new_kpi():
    return {"renewableShareNow": 0.0, "renewableShareToday": 0.0, "renewableKWhToday": 0.0, "generatorKWhToday": 0.0,
            "loadKWhToday": 0.0, "unservedKWhToday": 0.0, "fuelUsedTodayL": 0.0, "co2AvoidedKgToday": 0.0,
            "totalGeneration": 0.0}


# ----------------------------------------------------------------- model
class PlantModel:
    def __init__(self, snapshot=None):
        self.S = snapshot or default_snapshot()
        self.events = []

    # --- helpers
    def breaker(self, bid):
        for b in self.S["substation"]["breakers"]:
            if b["id"] == bid:
                return b
        return None

    def is_closed(self, bid):
        b = self.breaker(bid)
        return b is not None and b["closed"]

    def feeder(self, fid):
        for f in self.S["loads"]["feeders"]:
            if f["id"] == fid:
                return f
        return None

    def has_fault(self, code):
        return code in self.S["activeFaults"]

    def noise(self, cycles_per_hour, channel):
        x = (self.S["simSeconds"] / 3600.0 * cycles_per_hour) % 10000.0
        return perlin01(x + channel * 13.37, channel * 7.13 + 0.37)

    def jitter(self, amp, channel):
        return (self.noise(90.0, channel) - 0.5) * 2.0 * amp

    def emit(self, severity, unit, message):
        self.events.append({"day": self.S["day"], "timeOfDay": self.S["timeOfDay"], "severity": severity,
                            "unit": unit, "message": message})

    def trip(self, bid, unit, reason):
        b = self.breaker(bid)
        if b is None or (not b["closed"] and b["tripped"]):
            return
        b["closed"] = False
        b["tripped"] = True
        self.emit("Critical", unit, f"{bid} TRIPPED - {reason}")

    def set_time_of_day(self, hours):
        hours = hours % 24.0
        self.S["simSeconds"] = (self.S["day"] - 1) * 86400.0 + hours * 3600.0
        self.S["timeOfDay"] = hours

    def advance(self, sim_dt, max_step=MAX_STEP):
        while sim_dt > 1e-4:
            dt = min(sim_dt, max_step)
            self.step(dt)
            sim_dt -= dt

    # =================================================================== step
    def step(self, dt):
        S = self.S
        dt_h = dt / 3600.0
        S["simSeconds"] += dt
        new_day = int(S["simSeconds"] // 86400) + 1
        if new_day != S["day"]:
            S["day"] = new_day
            S["kpi"] = _new_kpi()
        S["timeOfDay"] = (S["simSeconds"] % 86400.0) / 3600.0
        t = S["timeOfDay"]

        adj = -5.0 if S["weather"] == "Storm" else -2.0 if S["weather"] == "Cloudy" else 0.0
        S["ambientTemp"] = 24.0 + 7.0 * math.sin((t - 9.0) / 24.0 * 2 * math.pi) + adj + self.jitter(0.3, 1)

        self._solar(dt)
        self._wind(dt, dt_h)
        self._loads(t)

        sol, gen, bat, sub = S["solar"], S["generator"], S["battery"], S["substation"]
        pv_avail = sol["availablePower"] if (sol["inverterOnline"] and self.is_closed(CB_PV)) else 0.0
        wind_avail = S["wind"]["availablePower"] if self.is_closed(CB_WIND) else 0.0
        renew = pv_avail + wind_avail

        bess_ok = self.is_closed(CB_BESS) and not bat["bmsTrip"]
        charge_lim = bat["maxPowerKW"] * clamp01((95 - bat["soc"]) / 8) if bess_ok and bat["soc"] < 95 else 0.0
        disch_lim = bat["maxPowerKW"] * clamp01((bat["soc"] - 10) / 8) if bess_ok and bat["soc"] > 10 else 0.0

        sub["transformerOnline"] = self.is_closed(CB_TR)
        demand = 0.0
        for f in S["loads"]["feeders"]:
            f["energized"] = sub["transformerOnline"] and self.is_closed("CB-" + f["id"]) and not f["shed"]
            if f["energized"]:
                demand += f["demand"]
        S["loads"]["totalDemand"] = sum(f["demand"] for f in S["loads"]["feeders"])

        net = demand - renew
        self._generator(dt, net, disch_lim, bat["soc"])

        gen_out = 0.0
        if gen["state"] == "Running" and self.is_closed(CB_GEN):
            want = net
            if bat["soc"] < 80:
                want += min(charge_lim, 0.6 * bat["maxPowerKW"])
            gen_out = clamp(want, 0.3 * gen["ratedKW"], gen["ratedKW"])

        residual = net - gen_out
        batt_p = min(residual, disch_lim) if residual > 0 else -min(-residual, charge_lim)
        after = residual - batt_p
        unmet = max(0.0, after)
        curtail = max(0.0, -after)

        pv_curt = min(curtail, pv_avail)
        wind_curt = min(curtail - pv_curt, wind_avail)
        pv_out = pv_avail - pv_curt
        wind_out = wind_avail - wind_curt
        sol["curtailed"] = pv_curt
        sol["acPower"] = pv_out
        sol["dcPower"] = pv_out / (sol["inverterEff"] / 100.0) if sol["inverterEff"] > 1 else 0.0
        S["wind"]["curtailed"] = wind_curt
        S["wind"]["totalPower"] = wind_out
        scale = wind_out / wind_avail if wind_avail > 0.01 else 0.0
        for tb in S["wind"]["turbines"]:
            tb["power"] = tb["power"] * scale if self.is_closed(CB_WIND) else 0.0
            if wind_curt > 1 and tb["state"] == "Running":
                tb["pitch"] = max(tb["pitch"], 8 + 20 * (1 - scale))

        gen["power"] = gen_out
        bat["power"] = batt_p

        ratio = clamp01((demand - unmet) / demand) if demand > 0.01 else 0.0
        S["loads"]["totalServed"] = 0.0
        for f in S["loads"]["feeders"]:
            f["served"] = f["demand"] * ratio if f["energized"] else 0.0
            S["loads"]["totalServed"] += f["served"]
        S["loads"]["unserved"] = unmet
        S["ems"]["lastUnmet"] = unmet

        self._battery(dt, dt_h, batt_p)
        self._gen_thermal_fuel(dt, dt_h)
        self._transformer(dt)
        self._frequency(dt, demand, unmet)
        self._load_management(dt, renew, disch_lim)

        fl = S["flow"]
        fl.update(pvToBus=pv_out, windToBus=wind_out, genToBus=gen_out, bessToBus=batt_p,
                  busToTransformer=S["loads"]["totalServed"],
                  f1=self.feeder(F1)["served"], f2=self.feeder(F2)["served"], f3=self.feeder(F3)["served"])

        k = S["kpi"]
        renew_out = pv_out + wind_out
        k["totalGeneration"] = renew_out + gen_out + max(0.0, batt_p)
        k["renewableShareNow"] = renew_out / (renew_out + gen_out) * 100 if (renew_out + gen_out) > 0.1 else 0.0
        k["renewableKWhToday"] += renew_out * dt_h
        k["generatorKWhToday"] += gen_out * dt_h
        k["loadKWhToday"] += S["loads"]["totalServed"] * dt_h
        k["unservedKWhToday"] += unmet * dt_h
        k["fuelUsedTodayL"] += gen["fuelRateLph"] * dt_h
        k["co2AvoidedKgToday"] = k["renewableKWhToday"] * 0.7
        tot = k["renewableKWhToday"] + k["generatorKWhToday"]
        k["renewableShareToday"] = k["renewableKWhToday"] / tot * 100 if tot > 0.01 else 0.0

    # =================================================================== units
    def _solar(self, dt):
        S, sol = self.S, self.S["solar"]
        t = S["timeOfDay"]
        sun_s = math.sin((t - 6) / 12 * math.pi) if 6 < t < 18 else 0.0
        clear = 1000.0 * (sun_s ** 1.15)
        if S["weather"] == "Cloudy":
            cloud = 0.2 + 0.45 * self.noise(4, 3)
        elif S["weather"] == "Storm":
            cloud = 0.08 + 0.12 * self.noise(6, 4)
        else:
            cloud = 0.97 + 0.03 * self.noise(3, 2)
        g = max(0.0, clear * cloud * (1 + self.jitter(0.01, 5)))
        sol["irradiance"] = g
        sol["panelTemp"] += (S["ambientTemp"] + 0.032 * g - sol["panelTemp"]) * lag(dt, 600)

        faulted = self.has_fault(FAULT_PV_INVERTER)
        if faulted and sol["inverterOnline"]:
            self.emit("Critical", SOLAR, "PV central inverter TRIPPED (IGBT over-temperature)")
        if not faulted and not sol["inverterOnline"]:
            self.emit("Info", SOLAR, "PV inverter back online")
        sol["inverterOnline"] = not faulted

        dc_avail = max(0.0, sol["ratedKWp"] * g / 1000 * (1 - 0.0038 * (sol["panelTemp"] - 25)) * 0.96)
        lf = dc_avail / (sol["ratedKWp"] * 0.9)
        eff = 0.976 - 0.07 * math.exp(-lf * 12) if dc_avail > 0.5 else 0.0
        can_export = sol["inverterOnline"] and self.is_closed(CB_PV)
        sol["inverterEff"] = eff * 100 if can_export else 0.0
        sol["availablePower"] = dc_avail * eff if can_export else 0.0
        voc = (600 + 80 * clamp01(g / 150)) * (1 - 0.0035 * (sol["panelTemp"] - 25)) if g > 5 else g * 8
        sol["dcVoltage"] = voc if can_export else voc * 1.12

    def _wind(self, dt, dt_h):
        S, w = self.S, self.S["wind"]
        t = S["timeOfDay"]
        if S["weather"] == "Cloudy":
            v_base = 8 + 5 * self.noise(2, 11)
        elif S["weather"] == "Storm":
            v_base = 17 + 12 * self.noise(3, 12)
        else:
            v_base = 5.5 + 4.5 * self.noise(1.5, 10) + 1.2 * math.sin((t - 8) / 24 * 2 * math.pi)
        if S["windOverride"] >= 0:
            v_base = S["windOverride"]
        v = max(0.0, v_base + self.jitter(0.15 if S["windOverride"] >= 0 else 0.4, 13))
        w["windSpeed"] = v
        w["windDir"] = 300 + 40 * (self.noise(0.5, 14) - 0.5) * 2

        avail = 0.0
        for i, tb in enumerate(w["turbines"]):
            vi = max(0.0, v * (1 + 0.12 * (self.noise(5, 20 + i) - 0.5)) * (0.97 if i == 1 else 1.0))
            tb["windSpeed"] = vi
            forced = i == 1 and self.has_fault(FAULT_WT_TRIP)
            if forced and tb["state"] != "Tripped":
                tb["state"] = "Tripped"
                self.emit("Critical", tb["id"], f"{tb['id']} emergency stop - converter fault, rotor brake applied")
                S["substation"]["freqTransient"] -= min(0.6, tb["power"] / max(100.0, S["loads"]["totalServed"]) * 1.6)
            if tb["state"] != "Tripped":
                if tb["state"] == "CutOut":
                    if vi < 20:
                        tb["state"] = "Running"
                        self.emit("Info", tb["id"], f"{tb['id']} restarted after storm cut-out")
                elif vi >= 25:
                    tb["state"] = "CutOut"
                    self.emit("Warning", tb["id"], f"{tb['id']} storm cut-out (wind {vi:.1f} m/s), blades feathered")
                else:
                    tb["state"] = "Idle" if vi < 3 else "Running"

            p_avail = wind_power_curve(vi) * tb["ratedKW"] if tb["state"] == "Running" else 0.0
            if tb["state"] in ("Running", "Idle"):
                rpm_target = vi * 0.8 if vi < 2 else min(16.0, 1.35 * vi + 1)
            else:
                rpm_target = 0.0
            tb["rpm"] += (rpm_target - tb["rpm"]) * lag(dt, 8 if tb["state"] == "Tripped" else 20)
            if tb["rpm"] < 0.02:
                tb["rpm"] = 0.0
            tb["pitch"] = max(0.0, (vi - 12) * 2.2) if tb["state"] == "Running" else (2.0 if tb["state"] == "Idle" else 88.0)

            if i == 0 and self.has_fault(FAULT_WT_BEARING) and tb["rpm"] > 0.5:
                tb["degradation"] = min(1.0, tb["degradation"] + 0.25 * dt_h * (0.4 + 0.6 * tb["rpm"] / 16))
            d = tb["degradation"]
            if tb["rpm"] > 0.5:
                tb["vibration"] = 0.7 + 0.09 * tb["rpm"] + d * d * 11.5 * (0.4 + 0.6 * tb["rpm"] / 16) + self.jitter(0.12, 30 + i)
            else:
                tb["vibration"] = 0.15 + abs(self.jitter(0.05, 30 + i))
            tb["vibration"] = max(0.05, tb["vibration"])

            if tb["vibration"] > VIB_TRIP and tb["state"] != "Tripped":
                tb["state"] = "Tripped"
                self.emit("Critical", tb["id"], f"{tb['id']} TRIPPED on gearbox high vibration ({tb['vibration']:.1f} mm/s)")
                S["substation"]["freqTransient"] -= min(0.6, tb["power"] / max(100.0, S["loads"]["totalServed"]) * 1.6)
                p_avail = 0.0
            if tb["state"] == "Tripped":
                p_avail = 0.0
            tb["power"] = p_avail
            target = S["ambientTemp"] + 12 + 45 * (p_avail / tb["ratedKW"]) + d * 28
            tb["genTemp"] += (target - tb["genTemp"]) * lag(dt, 900)
            avail += p_avail
        w["availablePower"] = avail

    def _loads(self, t):
        L = self.S["loads"]
        base_total = 0.0
        for k, f in enumerate(L["feeders"]):
            f["demand"] = feeder_base_demand(f["id"], t) * (1 + self.jitter(0.03, 40 + k))
            base_total += f["demand"]
        L["extraActive"] = L["extraLoadPct"] > 0.01 and in_window(t, L["extraStartHour"], L["extraEndHour"])
        if L["extraActive"]:
            self.feeder(F2)["demand"] += base_total * L["extraLoadPct"] / 100.0

    def _set_gen_state(self, state, msg, severity):
        g = self.S["generator"]
        g["state"] = state
        g["stateTimer"] = 0.0
        g["stopConditionTimer"] = 0.0
        self.emit(severity, GEN, msg)

    def _generator(self, dt, net, disch_lim, soc):
        S, g = self.S, self.S["generator"]
        auto = g["mode"] == "Auto"
        g["stateTimer"] += dt
        any_shed = any(f["shed"] for f in S["loads"]["feeders"])
        st = g["state"]
        if st == "Standby":
            if auto and g["fuelLevel"] > 1:
                reason = None
                if S["ems"]["lastUnmet"] > 1:
                    reason = "unserved load"
                elif net > disch_lim + 1:
                    reason = f"deficit {net:.0f} kW exceeds BESS capability"
                elif net > 0 and soc < 25:
                    reason = f"low battery SoC {soc:.0f}%"
                elif any_shed:
                    reason = "restore shed feeders"
                if reason:
                    self._set_gen_state("Starting", f"Generator AUTO-START ({reason})", "Warning")
        elif st == "Starting":
            if g["stateTimer"] >= GEN_START_S:
                if self.has_fault(FAULT_GEN_FAILSTART):
                    self._set_gen_state("Fault", "Generator FAILED TO START (fuel injection fault)", "Critical")
                else:
                    self._set_gen_state("Running", "Generator running & synchronized to busbar", "Info")
        elif st == "Running":
            if g["fuelLevel"] <= 0.1:
                self._set_gen_state("Fault", "Generator stopped - OUT OF FUEL", "Critical")
            elif auto and g["stateTimer"] > 1800:
                cond = ((net < -30 and soc > 35) or (soc > 78 and net < disch_lim * 0.6)) and not any_shed
                g["stopConditionTimer"] = g["stopConditionTimer"] + dt if cond else 0.0
                if g["stopConditionTimer"] > 600:
                    self._set_gen_state("Cooldown", "Generator AUTO-STOP (renewables + BESS sufficient)", "Info")
        elif st == "Cooldown":
            if g["stateTimer"] > GEN_COOLDOWN_S:
                self._set_gen_state("Standby", "Generator in standby", "Info")
        elif st == "Fault":
            if not self.has_fault(FAULT_GEN_FAILSTART) and g["fuelLevel"] > 1 and g["stateTimer"] > 5:
                self._set_gen_state("Standby", "Generator fault reset - standby", "Info")

    def _gen_thermal_fuel(self, dt, dt_h):
        g = self.S["generator"]
        if g["state"] == "Running":
            g["fuelRateLph"] = 6 + 0.24 * g["power"]
            target = 180 + 340 * g["power"] / g["ratedKW"]
            g["runHours"] += dt_h
        elif g["state"] == "Starting":
            g["fuelRateLph"] = 4.0
            target = 120.0
        else:
            g["fuelRateLph"] = 0.0
            target = self.S["ambientTemp"] + 5
        g["exhaustTemp"] += (target - g["exhaustTemp"]) * lag(dt, 120)
        g["fuelLevel"] = max(0.0, g["fuelLevel"] - g["fuelRateLph"] * dt_h / g["fuelTankL"] * 100)

    def _battery(self, dt, dt_h, batt_p):
        S, b = self.S, self.S["battery"]
        e = batt_p / 0.96 if batt_p > 0 else batt_p * 0.96
        b["soc"] = clamp(b["soc"] - e * dt_h / b["capacityKWh"] * 100, 0, 100)
        target = 24 + 0.012 * abs(batt_p) + (S["ambientTemp"] - 25) * 0.15 + (38 if self.has_fault(FAULT_BESS_THERMAL) else 0)
        b["cellTemp"] += (target - b["cellTemp"]) * lag(dt, 1200)
        if b["cellTemp"] > BESS_TRIP_TEMP and not b["bmsTrip"]:
            b["bmsTrip"] = True
            self.trip(CB_BESS, BESS, f"BMS over-temperature {b['cellTemp']:.1f} C")
        elif b["bmsTrip"] and b["cellTemp"] < 40 and not self.has_fault(FAULT_BESS_THERMAL):
            b["bmsTrip"] = False
            self.emit("Info", BESS, "BMS temperature normal - ready (close CB-BESS / Reset trips)")
        b["state"] = "Tripped" if b["bmsTrip"] else "Discharging" if batt_p > 2 else "Charging" if batt_p < -2 else "Idle"
        b["voltage"] = 700 + 1.4 * b["soc"] - 0.04 * batt_p

    def _transformer(self, dt):
        S, sub = self.S, self.S["substation"]
        cooling_fault = self.has_fault(FAULT_TR_COOLING)
        sub["loadKVA"] = S["loads"]["totalServed"] / sub["powerFactor"]
        K = sub["loadKVA"] / sub["ratingKVA"]
        sub["loadPercent"] = K * 100
        R = 6.0
        rise = 52 * ((K * K * R + 1) / (R + 1)) ** 0.9 * (2.6 if cooling_fault else 1.0)
        sub["oilTemp"] += (S["ambientTemp"] + rise - sub["oilTemp"]) * lag(dt, 3600)
        sub["hotSpotTemp"] = sub["oilTemp"] + 23 * (K ** 1.6) * (1.3 if cooling_fault else 1.0)
        sub["agingFactor"] = math.exp(15000 / 383 - 15000 / (sub["hotSpotTemp"] + 273))
        if sub["transformerOnline"]:
            if sub["oilTemp"] > OIL_TRIP:
                self.trip(CB_TR, SUB, f"Transformer top-oil over-temperature {sub['oilTemp']:.0f} C (Buchholz/OTI)")
            sub["overloadTimer"] = sub["overloadTimer"] + dt if K > OVERLOAD_TRIP_K else max(0.0, sub["overloadTimer"] - dt)
            if sub["overloadTimer"] > 300:
                self.trip(CB_TR, SUB, f"Transformer OVERLOAD {K * 100:.0f}% (thermal overcurrent)")
        else:
            sub["overloadTimer"] = 0.0

    def _frequency(self, dt, demand, unmet):
        sub = self.S["substation"]
        target = 50.0
        if demand > 1 and unmet > 0.5:
            target = 50 - 5 * unmet / demand
        target = max(47.5, target)
        sub["freqTransient"] *= math.exp(-dt / 40)
        base = sub["frequency"] - sub["freqTransient"]
        base += (target - base) * lag(dt, 4)
        sub["frequency"] = base + sub["freqTransient"] + self.jitter(0.012, 50)
        sub["busVoltageKV"] = 11 * (1 - 0.02 * clamp01(sub["loadPercent"] / 100)) + self.jitter(0.02, 51) if sub["transformerOnline"] else 0.0

    def _shed_next(self, reason):
        for fid in SHED_ORDER:
            f = self.feeder(fid)
            if not f["shed"] and f["energized"]:
                f["shed"] = True
                f["shedTimer"] = 0.0
                self.S["ems"]["lastAction"] = f"Shed {fid}"
                self.emit("Critical", fid, f"LOAD SHEDDING {fid} {f['name']} - {reason}")
                return True
        return False

    def _load_management(self, dt, renew, disch_lim):
        S, sub, ems = self.S, self.S["substation"], self.S["ems"]
        ems["shedCooldown"] = max(0.0, ems["shedCooldown"] - dt)
        ems["ufTimer"] = ems["ufTimer"] + dt if sub["frequency"] < UF_THRESHOLD else 0.0
        if ems["ufTimer"] > 2 and ems["shedCooldown"] <= 0:
            if self._shed_next(f"UFLS: frequency {sub['frequency']:.2f} Hz"):
                ems["shedCooldown"] = 30.0
            ems["ufTimer"] = 0.0
        if not S["emsAutoLoadManagement"]:
            return
        K = sub["loadPercent"] / 100
        ems["overloadMgmtTimer"] = ems["overloadMgmtTimer"] + dt if (K > 1.05 and sub["transformerOnline"]) else 0.0
        relief_delay = 90.0 if K > 1.15 else 600.0
        if sub["transformerOnline"] and ems["shedCooldown"] <= 0 and (sub["oilTemp"] > OIL_SHED or ems["overloadMgmtTimer"] > relief_delay):
            why = f"transformer oil {sub['oilTemp']:.0f} C" if sub["oilTemp"] > OIL_SHED else f"transformer overload {K * 100:.0f}%"
            if self._shed_next("EMS overload relief: " + why):
                ems["shedCooldown"] = 300.0
            ems["overloadMgmtTimer"] = 0.0

        candidate = None
        for fid in RESTORE_ORDER:
            f = self.feeder(fid)
            if f["shed"]:
                candidate = f
                break
        for f in S["loads"]["feeders"]:
            if f["shed"]:
                f["shedTimer"] += dt
        if candidate is None:
            ems["restoreTimer"] = 0.0
            return
        gen = S["generator"]
        gen_cap = gen["ratedKW"] if (gen["state"] == "Running" and self.is_closed(CB_GEN)) else 0.0
        margin = renew + gen_cap + disch_lim - S["loads"]["totalServed"]
        k_after = (S["loads"]["totalServed"] + candidate["demand"]) / sub["powerFactor"] / sub["ratingKVA"]
        ok = sub["frequency"] > 49.8 and sub["oilTemp"] < 80 and k_after < 0.95 and margin > candidate["demand"] * 1.1
        ems["restoreTimer"] = ems["restoreTimer"] + dt if ok else 0.0
        if ems["restoreTimer"] > 600 and ems["shedCooldown"] <= 0:
            candidate["shed"] = False
            candidate["shedTimer"] = 0.0
            ems["restoreTimer"] = 0.0
            ems["shedCooldown"] = 300.0
            ems["lastAction"] = f"Restored {candidate['id']}"
            self.emit("Info", candidate["id"], f"EMS restored feeder {candidate['id']} {candidate['name']}")

    # =================================================================== commands
    def apply(self, c):
        S = self.S
        cmd = c.get("cmd") or ""
        target = c.get("target") or ""
        value = c.get("value") or ""
        number = float(c.get("number") or 0)
        who = c.get("origin") or "operator"
        if cmd == "breaker":
            b = self.breaker(target)
            if b is None:
                return
            close = value in ("close", "on", "true")
            if close and b["id"] == CB_BESS and S["battery"]["bmsTrip"]:
                self.emit("Warning", BESS, "CB-BESS close blocked - BMS trip active")
                return
            b["closed"] = close
            if close:
                b["tripped"] = False
            self.emit("Info", unit_for_breaker(b["id"]), f"{b['id']} {'CLOSED' if close else 'OPENED'} by {who}")
        elif cmd == "generator":
            g = S["generator"]
            a = target.upper()
            if a == "START" and g["state"] in ("Standby", "Cooldown"):
                self._set_gen_state("Starting", f"Generator START command ({who})", "Info")
            elif a == "STOP":
                if g["state"] == "Running":
                    self._set_gen_state("Cooldown", f"Generator STOP command ({who})", "Info")
                elif g["state"] == "Starting":
                    self._set_gen_state("Standby", f"Generator start aborted ({who})", "Info")
            elif a == "AUTO":
                g["mode"] = "Auto"
                self.emit("Info", GEN, "Generator mode AUTO")
            elif a == "MANUAL":
                g["mode"] = "Manual"
                self.emit("Info", GEN, "Generator mode MANUAL")
        elif cmd == "refuel":
            S["generator"]["fuelLevel"] = 100.0
            self.emit("Info", GEN, "Generator fuel tank refilled")
        elif cmd == "fault":
            if target and target not in S["activeFaults"]:
                S["activeFaults"].append(target)
                self.emit("Warning", unit_for_fault(target), f"FAULT INJECTED: {target}")
        elif cmd == "clear_faults":
            self.clear_faults()
        elif cmd == "reset_trips":
            self.reset_trips()
        elif cmd == "weather":
            S["weather"] = target
            self.emit("Info", SUB, f"Weather set to {target}")
        elif cmd == "time":
            self.set_time_of_day(number)
        elif cmd == "wind":
            S["windOverride"] = number
        elif cmd == "extra_load":
            L = S["loads"]
            L["extraLoadPct"] = max(0.0, number)
            L["extraStartHour"] = float(c.get("number2") or 0)
            L["extraEndHour"] = float(c.get("number3") or 0)
            self.emit("Info", F2, f"New load connected: +{number:.0f}%" if number > 0 else "Extra load removed")
        elif cmd == "ems":
            S["emsAutoLoadManagement"] = value in ("on", "true")
            self.emit("Info", SUB, f"EMS automatic load management {'ON' if S['emsAutoLoadManagement'] else 'OFF'}")
        elif cmd == "soc":
            S["battery"]["soc"] = clamp(number, 0, 100)
            self.emit("Info", BESS, f"[SIM] BESS SoC set to {S['battery']['soc']:.0f}%")
        elif cmd == "restore_feeders":
            for f in S["loads"]["feeders"]:
                f["shed"] = False
            self.emit("Info", SUB, "All feeders restored by operator")

    def clear_faults(self):
        S = self.S
        S["activeFaults"].clear()
        for tb in S["wind"]["turbines"]:
            tb["degradation"] = 0.0
            if tb["state"] == "Tripped":
                tb["state"] = "Idle"
        if S["generator"]["state"] == "Fault":
            S["generator"]["state"] = "Standby"
            S["generator"]["stateTimer"] = 0.0
        self.emit("Info", SUB, "All faults cleared - maintenance completed")
        self.reset_trips()

    def reset_trips(self):
        S = self.S
        for b in S["substation"]["breakers"]:
            if not b["tripped"]:
                continue
            if b["id"] == CB_BESS and S["battery"]["bmsTrip"]:
                continue
            b["tripped"] = False
            b["closed"] = True
            self.emit("Info", unit_for_breaker(b["id"]), f"{b['id']} reset & reclosed")
        S["substation"]["overloadTimer"] = 0.0

    def clone(self):
        return PlantModel(copy.deepcopy(self.S))


def unit_for_breaker(bid):
    return {CB_PV: SOLAR, CB_WIND: WIND, CB_GEN: GEN, CB_BESS: BESS, CB_F1: F1, CB_F2: F2, CB_F3: F3}.get(bid, SUB)


def unit_for_fault(code):
    return {FAULT_WT_TRIP: "WT-2", FAULT_WT_BEARING: "WT-1", FAULT_PV_INVERTER: SOLAR,
            FAULT_BESS_THERMAL: BESS, FAULT_GEN_FAILSTART: GEN}.get(code, SUB)
