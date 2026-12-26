using System;
using System.Collections.Generic;
using UnityEngine;

// ============================================================================
//  PlantModel - physics + Energy Management System (EMS) + protection logic
//  of the hybrid microgrid. Pure C# (no scene dependencies) so it can be:
//    * stepped live by PlantController (internal SCADA simulator)
//    * cloned and fast-forwarded for What-If forecasting
//  The Python SCADA simulator (Tools/scada_simulator) is a 1:1 port of this file.
// ============================================================================
namespace HybridPlant
{
    public class PlantModel
    {
        public PlantSnapshot S;
        public readonly List<PlantEvent> Events = new List<PlantEvent>();
        public const float MaxStep = 5f; // seconds of simulated time per integration step

        // Protection / EMS thresholds
        public const float VibTrip = 11f;            // mm/s  (ISO 10816 zone D)
        public const float OilTrip = 110f;           // degC
        public const float OilShed = 95f;            // degC  -> EMS sheds non-critical load
        public const float OverloadTripK = 1.2f;     // 120 % for 5 min -> trip
        public const float BessTripTemp = 55f;       // degC
        public const float UfThreshold = 49.2f;      // Hz under-frequency load shedding
        public const float GenStartSeconds = 60f;
        public const float GenCooldownSeconds = 180f;

        public PlantModel(PlantSnapshot s = null)
        {
            S = s ?? PlantSnapshot.CreateDefault();
            Normalize();
        }

        public PlantModel Clone() => new PlantModel(JsonUtility.FromJson<PlantSnapshot>(JsonUtility.ToJson(S)));

        public static PlantSnapshot CloneSnapshot(PlantSnapshot s) => JsonUtility.FromJson<PlantSnapshot>(JsonUtility.ToJson(s));

        /// <summary>Make sure arrays exist (snapshots can arrive from MQTT / JSON).</summary>
        public void Normalize()
        {
            var d = PlantSnapshot.CreateDefault();
            if (S.solar == null) S.solar = d.solar;
            if (S.wind == null) S.wind = d.wind;
            if (S.wind.turbines == null || S.wind.turbines.Length == 0) S.wind.turbines = d.wind.turbines;
            if (S.generator == null) S.generator = d.generator;
            if (S.battery == null) S.battery = d.battery;
            if (S.substation == null) S.substation = d.substation;
            if (S.substation.breakers == null || S.substation.breakers.Length == 0) S.substation.breakers = d.substation.breakers;
            if (S.loads == null) S.loads = d.loads;
            if (S.loads.feeders == null || S.loads.feeders.Length == 0) S.loads.feeders = d.loads.feeders;
            if (S.flow == null) S.flow = new FlowData();
            if (S.kpi == null) S.kpi = new KpiData();
            if (S.ems == null) S.ems = new EmsData();
            if (S.activeFaults == null) S.activeFaults = new List<string>();
        }

        // ------------------------------------------------------------------ time
        public void Advance(float simDt)
        {
            while (simDt > 1e-4f)
            {
                float dt = Mathf.Min(simDt, MaxStep);
                Step(dt);
                simDt -= dt;
            }
        }

        public void SetTimeOfDay(float hours)
        {
            hours = Mathf.Repeat(hours, 24f);
            S.simSeconds = (S.day - 1) * 86400.0 + hours * 3600.0;
            S.timeOfDay = hours;
        }

        // ------------------------------------------------------------------ noise (deterministic)
        float Noise(float cyclesPerHour, float channel)
        {
            float x = (float)((S.simSeconds / 3600.0 * cyclesPerHour) % 10000.0);
            return Mathf.PerlinNoise(x + channel * 13.37f, channel * 7.13f + 0.37f); // 0..1
        }

        float Jitter(float amplitude, float channel) => (Noise(90f, channel) - 0.5f) * 2f * amplitude;

        static float Lag(float dt, float tau) => 1f - Mathf.Exp(-dt / Mathf.Max(0.001f, tau));

        static float HourDiff(float a, float b)
        {
            float d = a - b;
            while (d > 12f) d -= 24f;
            while (d < -12f) d += 24f;
            return d;
        }

        static float Gauss(float t, float mu, float sigma)
        {
            float d = HourDiff(t, mu);
            return Mathf.Exp(-0.5f * d * d / (sigma * sigma));
        }

        static float Window(float t, float start, float end, float ramp)
        {
            float up = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start - ramp * 0.5f, start + ramp * 0.5f, t));
            float down = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(end - ramp * 0.5f, end + ramp * 0.5f, t));
            return up * (1f - down);
        }

        public static bool InWindow(float t, float start, float end)
        {
            if (Mathf.Approximately(start, end)) return true;
            return start < end ? (t >= start && t < end) : (t >= start || t < end);
        }

        public static float FeederBaseDemand(string feederId, float t)
        {
            switch (feederId)
            {
                case PlantIds.F1: return 100f + 90f * Gauss(t, 7.5f, 1.3f) + 230f * Gauss(t, 20f, 2.2f) + 40f * Gauss(t, 13f, 3f);
                case PlantIds.F2: return 100f + 180f * Window(t, 8f, 17f, 1f);
                case PlantIds.F3: return 80f + 130f * Window(t, 8f, 18f, 1.5f) + 30f * Gauss(t, 20f, 2f);
            }
            return 0f;
        }

        public static float WindPowerCurve(float v)
        {
            const float vci = 3f, vr = 12f, vco = 25f;
            if (v < vci || v >= vco) return 0f;
            if (v >= vr) return 1f;
            return (v * v * v - vci * vci * vci) / (vr * vr * vr - vci * vci * vci);
        }

        void Emit(string severity, string unit, string message)
        {
            Events.Add(new PlantEvent { day = S.day, timeOfDay = S.timeOfDay, severity = severity, unit = unit, message = message });
        }

        void Trip(string breakerId, string unit, string reason)
        {
            var b = S.Breaker(breakerId);
            if (b == null || (!b.closed && b.tripped)) return;
            b.closed = false;
            b.tripped = true;
            Emit("Critical", unit, $"{breakerId} TRIPPED - {reason}");
        }

        // =====================================================================
        //  ONE SIMULATION STEP
        // =====================================================================
        public void Step(float dt)
        {
            float dtH = dt / 3600f;
            S.simSeconds += dt;
            int newDay = (int)(S.simSeconds / 86400.0) + 1;
            if (newDay != S.day)
            {
                S.day = newDay;
                S.kpi = new KpiData();
            }
            S.timeOfDay = (float)((S.simSeconds % 86400.0) / 3600.0);
            float t = S.timeOfDay;

            // ---------------------------------------------------------- weather
            float weatherTempAdj = S.weather == "Storm" ? -5f : S.weather == "Cloudy" ? -2f : 0f;
            S.ambientTemp = 24f + 7f * Mathf.Sin((t - 9f) / 24f * 2f * Mathf.PI) + weatherTempAdj + Jitter(0.3f, 1f);

            UpdateSolar(dt);
            UpdateWind(dt, dtH);
            UpdateLoads(t);

            // ---------------------------------------------------------- availability
            var sol = S.solar;
            var gen = S.generator;
            var bat = S.battery;
            var sub = S.substation;

            float pvAvail = (sol.inverterOnline && S.IsClosed(PlantIds.CB_PV)) ? sol.availablePower : 0f;
            float windAvail = S.IsClosed(PlantIds.CB_WIND) ? S.wind.availablePower : 0f;
            float renew = pvAvail + windAvail;

            bool bessAvail = S.IsClosed(PlantIds.CB_BESS) && !bat.bmsTrip;
            float chargeLim = bessAvail && bat.soc < 95f ? bat.maxPowerKW * Mathf.Clamp01((95f - bat.soc) / 8f) : 0f;
            float dischLim = bessAvail && bat.soc > 10f ? bat.maxPowerKW * Mathf.Clamp01((bat.soc - 10f) / 8f) : 0f;

            sub.transformerOnline = S.IsClosed(PlantIds.CB_TR);
            float demand = 0f;
            foreach (var f in S.loads.feeders)
            {
                f.energized = sub.transformerOnline && S.IsClosed("CB-" + f.id) && !f.shed;
                if (f.energized) demand += f.demand;
            }
            S.loads.totalDemand = 0f;
            foreach (var f in S.loads.feeders) S.loads.totalDemand += f.demand;

            float net = demand - renew;

            // ---------------------------------------------------------- generator state machine
            UpdateGenerator(dt, net, dischLim, bat.soc);

            float genOut = 0f;
            bool genOnBus = gen.state == "Running" && S.IsClosed(PlantIds.CB_GEN);
            if (genOnBus)
            {
                float want = net;
                if (bat.soc < 80f) want += Mathf.Min(chargeLim, 0.6f * bat.maxPowerKW); // cycle-charging: recharge BESS while running
                genOut = Mathf.Clamp(want, 0.3f * gen.ratedKW, gen.ratedKW);
            }

            // ---------------------------------------------------------- battery dispatch
            float residual = net - genOut;
            float battP = residual > 0f ? Mathf.Min(residual, dischLim) : -Mathf.Min(-residual, chargeLim);
            float after = residual - battP;
            float unmet = Mathf.Max(0f, after);
            float curtail = Mathf.Max(0f, -after);

            float pvCurt = Mathf.Min(curtail, pvAvail);
            float windCurt = Mathf.Min(curtail - pvCurt, windAvail);
            float pvOut = pvAvail - pvCurt;
            float windOut = windAvail - windCurt;
            sol.curtailed = pvCurt;
            sol.acPower = pvOut;
            sol.dcPower = sol.inverterEff > 1f ? pvOut / (sol.inverterEff / 100f) : 0f;
            S.wind.curtailed = windCurt;
            S.wind.totalPower = windOut;
            float windScale = windAvail > 0.01f ? windOut / windAvail : 0f;
            foreach (var tb in S.wind.turbines)
            {
                float avail = tb.power;
                tb.power = S.IsClosed(PlantIds.CB_WIND) ? avail * windScale : 0f;
                if (windCurt > 1f && tb.state == "Running") tb.pitch = Mathf.Max(tb.pitch, 8f + 20f * (1f - windScale));
            }

            gen.power = genOut;
            bat.power = battP;

            // serve feeders (brown-out shared proportionally if unmet)
            float servedRatio = demand > 0.01f ? Mathf.Clamp01((demand - unmet) / demand) : 0f;
            S.loads.totalServed = 0f;
            foreach (var f in S.loads.feeders)
            {
                f.served = f.energized ? f.demand * servedRatio : 0f;
                S.loads.totalServed += f.served;
            }
            S.loads.unserved = unmet;
            S.ems.lastUnmet = unmet;

            UpdateBattery(dt, dtH, battP);
            UpdateGeneratorThermalFuel(dt, dtH);
            UpdateTransformer(dt);
            UpdateFrequency(dt, demand, unmet);
            UpdateLoadManagement(dt, renew, dischLim);

            // ---------------------------------------------------------- flows & KPIs
            var fl = S.flow;
            fl.pvToBus = pvOut;
            fl.windToBus = windOut;
            fl.genToBus = genOut;
            fl.bessToBus = battP;
            fl.busToTransformer = S.loads.totalServed;
            fl.f1 = S.Feeder(PlantIds.F1).served;
            fl.f2 = S.Feeder(PlantIds.F2).served;
            fl.f3 = S.Feeder(PlantIds.F3).served;

            var k = S.kpi;
            float renewOut = pvOut + windOut;
            k.totalGeneration = renewOut + genOut + Mathf.Max(0f, battP);
            k.renewableShareNow = (renewOut + genOut) > 0.1f ? renewOut / (renewOut + genOut) * 100f : 0f;
            k.renewableKWhToday += renewOut * dtH;
            k.generatorKWhToday += genOut * dtH;
            k.loadKWhToday += S.loads.totalServed * dtH;
            k.unservedKWhToday += unmet * dtH;
            k.fuelUsedTodayL += gen.fuelRateLph * dtH;
            k.co2AvoidedKgToday = k.renewableKWhToday * 0.7f;
            float totalE = k.renewableKWhToday + k.generatorKWhToday;
            k.renewableShareToday = totalE > 0.01f ? k.renewableKWhToday / totalE * 100f : 0f;
        }

        // =====================================================================
        void UpdateSolar(float dt)
        {
            var sol = S.solar;
            float t = S.timeOfDay;
            float sunS = (t > 6f && t < 18f) ? Mathf.Sin((t - 6f) / 12f * Mathf.PI) : 0f;
            float clear = 1000f * Mathf.Pow(sunS, 1.15f);
            float cloud;
            switch (S.weather)
            {
                case "Cloudy": cloud = 0.2f + 0.45f * Noise(4f, 3f); break;
                case "Storm": cloud = 0.08f + 0.12f * Noise(6f, 4f); break;
                default: cloud = 0.97f + 0.03f * Noise(3f, 2f); break;
            }
            float g = Mathf.Max(0f, clear * cloud * (1f + Jitter(0.01f, 5f)));
            sol.irradiance = g;
            sol.panelTemp += (S.ambientTemp + 0.032f * g - sol.panelTemp) * Lag(dt, 600f);

            bool faulted = S.HasFault(PlantIds.FAULT_PV_INVERTER);
            if (faulted && sol.inverterOnline) Emit("Critical", PlantIds.SOLAR, "PV central inverter TRIPPED (IGBT over-temperature)");
            if (!faulted && !sol.inverterOnline) Emit("Info", PlantIds.SOLAR, "PV inverter back online");
            sol.inverterOnline = !faulted;

            float dcAvail = sol.ratedKWp * g / 1000f * (1f - 0.0038f * (sol.panelTemp - 25f)) * 0.96f;
            dcAvail = Mathf.Max(0f, dcAvail);
            float lf = dcAvail / (sol.ratedKWp * 0.9f);
            float eff = dcAvail > 0.5f ? 0.976f - 0.07f * Mathf.Exp(-lf * 12f) : 0f;
            bool canExport = sol.inverterOnline && S.IsClosed(PlantIds.CB_PV);
            sol.inverterEff = canExport ? eff * 100f : 0f;
            sol.availablePower = canExport ? dcAvail * eff : 0f;
            float voc = g > 5f ? (600f + 80f * Mathf.Clamp01(g / 150f)) * (1f - 0.0035f * (sol.panelTemp - 25f)) : g * 8f;
            sol.dcVoltage = canExport ? voc : voc * 1.12f; // open-circuit when inverter is not loading the strings
        }

        // =====================================================================
        void UpdateWind(float dt, float dtH)
        {
            var w = S.wind;
            float t = S.timeOfDay;
            float vBase;
            switch (S.weather)
            {
                case "Cloudy": vBase = 8f + 5f * Noise(2f, 11f); break;
                case "Storm": vBase = 17f + 12f * Noise(3f, 12f); break;
                default: vBase = 5.5f + 4.5f * Noise(1.5f, 10f) + 1.2f * Mathf.Sin((t - 8f) / 24f * 2f * Mathf.PI); break;
            }
            if (S.windOverride >= 0f) vBase = S.windOverride;
            float v = Mathf.Max(0f, vBase + Jitter(S.windOverride >= 0f ? 0.15f : 0.4f, 13f));
            w.windSpeed = v;
            w.windDir = 300f + 40f * (Noise(0.5f, 14f) - 0.5f) * 2f;

            float avail = 0f;
            for (int i = 0; i < w.turbines.Length; i++)
            {
                var tb = w.turbines[i];
                float vi = Mathf.Max(0f, v * (1f + 0.12f * (Noise(5f, 20f + i) - 0.5f)) * (i == 1 ? 0.97f : 1f));
                tb.windSpeed = vi;

                // ---- state machine
                bool forcedTrip = i == 1 && S.HasFault(PlantIds.FAULT_WT_TRIP);
                if (forcedTrip && tb.state != "Tripped")
                {
                    tb.state = "Tripped";
                    Emit("Critical", tb.id, $"{tb.id} emergency stop - converter fault, rotor brake applied");
                    S.substation.freqTransient -= Mathf.Min(0.6f, tb.power / Mathf.Max(100f, S.loads.totalServed) * 1.6f);
                }
                if (tb.state != "Tripped")
                {
                    if (tb.state == "CutOut") { if (vi < 20f) { tb.state = "Running"; Emit("Info", tb.id, $"{tb.id} restarted after storm cut-out"); } }
                    else if (vi >= 25f) { tb.state = "CutOut"; Emit("Warning", tb.id, $"{tb.id} storm cut-out (wind {vi:0.0} m/s), blades feathered"); }
                    else tb.state = vi < 3f ? "Idle" : "Running";
                }

                float pAvail = tb.state == "Running" ? WindPowerCurve(vi) * tb.ratedKW : 0f;
                float rpmTarget = (tb.state == "Running" || tb.state == "Idle")
                    ? (vi < 2f ? vi * 0.8f : Mathf.Min(16f, 1.35f * vi + 1f))
                    : 0f;
                tb.rpm += (rpmTarget - tb.rpm) * Lag(dt, tb.state == "Tripped" ? 8f : 20f);
                if (tb.rpm < 0.02f) tb.rpm = 0f;
                tb.pitch = tb.state == "Running" ? Mathf.Max(0f, (vi - 12f) * 2.2f) : (tb.state == "Idle" ? 2f : 88f);

                // ---- degradation (bearing wear fault on WT-1)
                if (i == 0 && S.HasFault(PlantIds.FAULT_WT_BEARING) && tb.rpm > 0.5f)
                    tb.degradation = Mathf.Min(1f, tb.degradation + 0.25f * dtH * (0.4f + 0.6f * tb.rpm / 16f));

                float d = tb.degradation;
                if (tb.rpm > 0.5f)
                    tb.vibration = 0.7f + 0.09f * tb.rpm + d * d * 11.5f * (0.4f + 0.6f * tb.rpm / 16f) + Jitter(0.12f, 30f + i);
                else
                    tb.vibration = 0.15f + Mathf.Abs(Jitter(0.05f, 30f + i));
                tb.vibration = Mathf.Max(0.05f, tb.vibration);

                if (tb.vibration > VibTrip && tb.state != "Tripped")
                {
                    tb.state = "Tripped";
                    Emit("Critical", tb.id, $"{tb.id} TRIPPED on gearbox high vibration ({tb.vibration:0.0} mm/s)");
                    S.substation.freqTransient -= Mathf.Min(0.6f, tb.power / Mathf.Max(100f, S.loads.totalServed) * 1.6f);
                    pAvail = 0f;
                }
                if (tb.state == "Tripped") pAvail = 0f;

                tb.power = pAvail;
                float tempTarget = S.ambientTemp + 12f + 45f * (pAvail / tb.ratedKW) + d * 28f;
                tb.genTemp += (tempTarget - tb.genTemp) * Lag(dt, 900f);
                avail += pAvail;
            }
            w.availablePower = avail;
        }

        // =====================================================================
        void UpdateLoads(float t)
        {
            var L = S.loads;
            float baseTotal = 0f;
            for (int k = 0; k < L.feeders.Length; k++)
            {
                var f = L.feeders[k];
                f.demand = FeederBaseDemand(f.id, t) * (1f + Jitter(0.03f, 40f + k));
                baseTotal += f.demand;
            }
            L.extraActive = L.extraLoadPct > 0.01f && InWindow(t, L.extraStartHour, L.extraEndHour);
            if (L.extraActive)
            {
                var f2 = S.Feeder(PlantIds.F2); // the new factory connects to the industrial feeder
                f2.demand += baseTotal * L.extraLoadPct / 100f;
            }
        }

        // =====================================================================
        void UpdateGenerator(float dt, float net, float dischLim, float soc)
        {
            var g = S.generator;
            bool auto = g.mode == "Auto";
            g.stateTimer += dt;
            bool anyShed = false;
            foreach (var f in S.loads.feeders) anyShed |= f.shed;

            switch (g.state)
            {
                case "Standby":
                    if (auto && g.fuelLevel > 1f)
                    {
                        string reason = null;
                        if (S.ems.lastUnmet > 1f) reason = "unserved load";
                        else if (net > dischLim + 1f) reason = $"deficit {net:0} kW exceeds BESS capability";
                        else if (net > 0f && soc < 25f) reason = $"low battery SoC {soc:0}%";
                        else if (anyShed) reason = "restore shed feeders";
                        if (reason != null) SetGenState("Starting", $"Generator AUTO-START ({reason})", "Warning");
                    }
                    break;
                case "Starting":
                    if (g.stateTimer >= GenStartSeconds)
                    {
                        if (S.HasFault(PlantIds.FAULT_GEN_FAILSTART))
                            SetGenState("Fault", "Generator FAILED TO START (fuel injection fault)", "Critical");
                        else
                            SetGenState("Running", "Generator running & synchronized to busbar", "Info");
                    }
                    break;
                case "Running":
                    if (g.fuelLevel <= 0.1f) { SetGenState("Fault", "Generator stopped - OUT OF FUEL", "Critical"); break; }
                    if (auto && g.stateTimer > 1800f)
                    {
                        bool cond = (net < -30f && soc > 35f) || (soc > 78f && net < dischLim * 0.6f);
                        cond &= !anyShed;
                        g.stopConditionTimer = cond ? g.stopConditionTimer + dt : 0f;
                        if (g.stopConditionTimer > 600f) SetGenState("Cooldown", "Generator AUTO-STOP (renewables + BESS sufficient)", "Info");
                    }
                    break;
                case "Cooldown":
                    if (g.stateTimer > GenCooldownSeconds) SetGenState("Standby", "Generator in standby", "Info");
                    break;
                case "Fault":
                    if (!S.HasFault(PlantIds.FAULT_GEN_FAILSTART) && g.fuelLevel > 1f && g.stateTimer > 5f)
                        SetGenState("Standby", "Generator fault reset - standby", "Info");
                    break;
            }
        }

        void SetGenState(string state, string msg, string severity)
        {
            var g = S.generator;
            g.state = state;
            g.stateTimer = 0f;
            g.stopConditionTimer = 0f;
            Emit(severity, PlantIds.GEN, msg);
        }

        void UpdateGeneratorThermalFuel(float dt, float dtH)
        {
            var g = S.generator;
            float target;
            if (g.state == "Running") { g.fuelRateLph = 6f + 0.24f * g.power; target = 180f + 340f * g.power / g.ratedKW; g.runHours += dtH; }
            else if (g.state == "Starting") { g.fuelRateLph = 4f; target = 120f; }
            else { g.fuelRateLph = 0f; target = S.ambientTemp + 5f; }
            g.exhaustTemp += (target - g.exhaustTemp) * Lag(dt, 120f);
            g.fuelLevel = Mathf.Max(0f, g.fuelLevel - g.fuelRateLph * dtH / g.fuelTankL * 100f);
        }

        // =====================================================================
        void UpdateBattery(float dt, float dtH, float battP)
        {
            var b = S.battery;
            float e = battP > 0f ? battP / 0.96f : battP * 0.96f;
            b.soc = Mathf.Clamp(b.soc - e * dtH / b.capacityKWh * 100f, 0f, 100f);
            float target = 24f + 0.012f * Mathf.Abs(battP) + (S.ambientTemp - 25f) * 0.15f + (S.HasFault(PlantIds.FAULT_BESS_THERMAL) ? 38f : 0f);
            b.cellTemp += (target - b.cellTemp) * Lag(dt, 1200f);
            if (b.cellTemp > BessTripTemp && !b.bmsTrip)
            {
                b.bmsTrip = true;
                Trip(PlantIds.CB_BESS, PlantIds.BESS, $"BMS over-temperature {b.cellTemp:0.0} C");
            }
            else if (b.bmsTrip && b.cellTemp < 40f && !S.HasFault(PlantIds.FAULT_BESS_THERMAL))
            {
                b.bmsTrip = false;
                Emit("Info", PlantIds.BESS, "BMS temperature normal - ready (close CB-BESS / Reset trips)");
            }
            b.state = b.bmsTrip ? "Tripped" : battP > 2f ? "Discharging" : battP < -2f ? "Charging" : "Idle";
            b.voltage = 700f + 1.4f * b.soc - 0.04f * battP;
        }

        // =====================================================================
        void UpdateTransformer(float dt)
        {
            var sub = S.substation;
            bool coolingFault = S.HasFault(PlantIds.FAULT_TR_COOLING);
            sub.loadKVA = S.loads.totalServed / sub.powerFactor;
            float K = sub.loadKVA / sub.ratingKVA;
            sub.loadPercent = K * 100f;
            const float R = 6f;
            float rise = 52f * Mathf.Pow((K * K * R + 1f) / (R + 1f), 0.9f) * (coolingFault ? 2.6f : 1f);
            sub.oilTemp += (S.ambientTemp + rise - sub.oilTemp) * Lag(dt, 3600f);
            sub.hotSpotTemp = sub.oilTemp + 23f * Mathf.Pow(K, 1.6f) * (coolingFault ? 1.3f : 1f);
            sub.agingFactor = Mathf.Exp(15000f / 383f - 15000f / (sub.hotSpotTemp + 273f));

            if (sub.transformerOnline)
            {
                if (sub.oilTemp > OilTrip) Trip(PlantIds.CB_TR, PlantIds.SUB, $"Transformer top-oil over-temperature {sub.oilTemp:0} C (Buchholz/OTI)");
                sub.overloadTimer = K > OverloadTripK ? sub.overloadTimer + dt : Mathf.Max(0f, sub.overloadTimer - dt);
                if (sub.overloadTimer > 300f) Trip(PlantIds.CB_TR, PlantIds.SUB, $"Transformer OVERLOAD {K * 100f:0}% (thermal overcurrent)");
            }
            else sub.overloadTimer = 0f;
        }

        // =====================================================================
        void UpdateFrequency(float dt, float demand, float unmet)
        {
            var sub = S.substation;
            float target = 50f;
            if (demand > 1f && unmet > 0.5f) target = 50f - 5f * unmet / demand;
            target = Mathf.Max(47.5f, target);
            sub.freqTransient *= Mathf.Exp(-dt / 40f);
            float baseF = sub.frequency - sub.freqTransient;
            baseF += (target - baseF) * Lag(dt, 4f);
            sub.frequency = baseF + sub.freqTransient + Jitter(0.012f, 50f);
            sub.busVoltageKV = sub.transformerOnline ? 11f * (1f - 0.02f * Mathf.Clamp01(sub.loadPercent / 100f)) + Jitter(0.02f, 51f) : 0f;
        }

        // =====================================================================
        //  EMS automatic load management: UFLS + transformer overload relief + restore
        // =====================================================================
        void UpdateLoadManagement(float dt, float renew, float dischLim)
        {
            var sub = S.substation;
            var ems = S.ems;
            ems.shedCooldown = Mathf.Max(0f, ems.shedCooldown - dt);

            // Under-frequency load shedding (always active - protection function)
            ems.ufTimer = sub.frequency < UfThreshold ? ems.ufTimer + dt : 0f;
            if (ems.ufTimer > 2f && ems.shedCooldown <= 0f)
            {
                if (ShedNext($"UFLS: frequency {sub.frequency:0.00} Hz")) ems.shedCooldown = 30f;
                ems.ufTimer = 0f;
            }

            if (!S.emsAutoLoadManagement) return;

            // Transformer overload relief (shed before protection trips)
            float K = sub.loadPercent / 100f;
            ems.overloadMgmtTimer = (K > 1.05f && sub.transformerOnline) ? ems.overloadMgmtTimer + dt : 0f;
            float reliefDelay = K > 1.15f ? 90f : 600f;
            if (sub.transformerOnline && ems.shedCooldown <= 0f && (sub.oilTemp > OilShed || ems.overloadMgmtTimer > reliefDelay))
            {
                string why = sub.oilTemp > OilShed ? $"transformer oil {sub.oilTemp:0} C" : $"transformer overload {K * 100f:0}%";
                if (ShedNext("EMS overload relief: " + why)) ems.shedCooldown = 300f;
                ems.overloadMgmtTimer = 0f;
            }

            // Restore shed feeders when there is margin
            FeederData candidate = null;
            foreach (var id in RestoreOrder)
            {
                var f = S.Feeder(id);
                if (f.shed) { candidate = f; break; }
            }
            foreach (var f in S.loads.feeders) if (f.shed) f.shedTimer += dt;
            if (candidate == null) { ems.restoreTimer = 0f; return; }

            float genCap = (S.generator.state == "Running" && S.IsClosed(PlantIds.CB_GEN)) ? S.generator.ratedKW : 0f;
            float margin = renew + genCap + dischLim - S.loads.totalServed;
            float kAfter = (S.loads.totalServed + candidate.demand) / sub.powerFactor / sub.ratingKVA;
            bool ok = sub.frequency > 49.8f && sub.oilTemp < 80f && kAfter < 0.95f && margin > candidate.demand * 1.1f;
            ems.restoreTimer = ok ? ems.restoreTimer + dt : 0f;
            if (ems.restoreTimer > 600f && ems.shedCooldown <= 0f)
            {
                candidate.shed = false;
                candidate.shedTimer = 0f;
                ems.restoreTimer = 0f;
                ems.shedCooldown = 300f;
                ems.lastAction = $"Restored {candidate.id}";
                Emit("Info", candidate.id, $"EMS restored feeder {candidate.id} {candidate.name}");
            }
        }

        static readonly string[] ShedOrder = { PlantIds.F2, PlantIds.F1 };    // never shed F3 (hospital, critical)
        static readonly string[] RestoreOrder = { PlantIds.F1, PlantIds.F2 };

        bool ShedNext(string reason)
        {
            foreach (var id in ShedOrder)
            {
                var f = S.Feeder(id);
                if (!f.shed && f.energized)
                {
                    f.shed = true;
                    f.shedTimer = 0f;
                    S.ems.lastAction = $"Shed {id}";
                    Emit("Critical", id, $"LOAD SHEDDING {id} {f.name} - {reason}");
                    return true;
                }
            }
            return false;
        }

        // =====================================================================
        //  COMMANDS (operator / MQTT)  -- identical semantics in the Python simulator
        // =====================================================================
        public void Apply(PlantCommand c)
        {
            if (c == null || string.IsNullOrEmpty(c.cmd)) return;
            string who = string.IsNullOrEmpty(c.origin) ? "operator" : c.origin;
            switch (c.cmd)
            {
                case "breaker":
                {
                    var b = S.Breaker(c.target);
                    if (b == null) return;
                    bool close = c.value == "close" || c.value == "on" || c.value == "true";
                    if (close && b.id == PlantIds.CB_BESS && S.battery.bmsTrip) { Emit("Warning", PlantIds.BESS, "CB-BESS close blocked - BMS trip active"); return; }
                    b.closed = close;
                    if (close) b.tripped = false;
                    Emit("Info", UnitForBreaker(b.id), $"{b.id} {(close ? "CLOSED" : "OPENED")} by {who}");
                    break;
                }
                case "generator":
                {
                    var g = S.generator;
                    switch ((c.target ?? "").ToUpperInvariant())
                    {
                        case "START":
                            if (g.state == "Standby" || g.state == "Cooldown") SetGenState("Starting", $"Generator START command ({who})", "Info");
                            break;
                        case "STOP":
                            if (g.state == "Running") SetGenState("Cooldown", $"Generator STOP command ({who})", "Info");
                            else if (g.state == "Starting") SetGenState("Standby", $"Generator start aborted ({who})", "Info");
                            break;
                        case "AUTO": g.mode = "Auto"; Emit("Info", PlantIds.GEN, "Generator mode AUTO"); break;
                        case "MANUAL": g.mode = "Manual"; Emit("Info", PlantIds.GEN, "Generator mode MANUAL"); break;
                    }
                    break;
                }
                case "refuel":
                    S.generator.fuelLevel = 100f;
                    Emit("Info", PlantIds.GEN, "Generator fuel tank refilled");
                    break;
                case "fault":
                    if (!S.activeFaults.Contains(c.target))
                    {
                        S.activeFaults.Add(c.target);
                        Emit("Warning", UnitForFault(c.target), $"FAULT INJECTED: {c.target}");
                    }
                    break;
                case "clear_faults":
                    ClearFaults();
                    break;
                case "reset_trips":
                    ResetTrips();
                    break;
                case "weather":
                    S.weather = c.target;
                    Emit("Info", PlantIds.SUB, $"Weather set to {c.target}");
                    break;
                case "time":
                    SetTimeOfDay(c.number);
                    break;
                case "wind":
                    S.windOverride = c.number;
                    break;
                case "extra_load":
                    S.loads.extraLoadPct = Mathf.Max(0f, c.number);
                    S.loads.extraStartHour = c.number2;
                    S.loads.extraEndHour = c.number3;
                    Emit("Info", PlantIds.F2, c.number > 0f ? $"New load connected: +{c.number:0}% ({c.number2:00}:00-{c.number3:00}:00)" : "Extra load removed");
                    break;
                case "ems":
                    S.emsAutoLoadManagement = c.value == "on" || c.value == "true";
                    Emit("Info", PlantIds.SUB, $"EMS automatic load management {(S.emsAutoLoadManagement ? "ON" : "OFF")}");
                    break;
                case "soc": // simulator-only: set battery state of charge for demo scenarios
                    S.battery.soc = Mathf.Clamp(c.number, 0f, 100f);
                    Emit("Info", PlantIds.BESS, $"[SIM] BESS SoC set to {S.battery.soc:0}%");
                    break;
                case "restore_feeders":
                    foreach (var f in S.loads.feeders) f.shed = false;
                    Emit("Info", PlantIds.SUB, "All feeders restored by operator");
                    break;
            }
        }

        public void ClearFaults()
        {
            S.activeFaults.Clear();
            foreach (var tb in S.wind.turbines)
            {
                tb.degradation = 0f;
                if (tb.state == "Tripped") tb.state = "Idle";
            }
            if (S.generator.state == "Fault") { S.generator.state = "Standby"; S.generator.stateTimer = 0f; }
            Emit("Info", PlantIds.SUB, "All faults cleared - maintenance completed");
            ResetTrips();
        }

        public void ResetTrips()
        {
            foreach (var b in S.substation.breakers)
            {
                if (!b.tripped) continue;
                if (b.id == PlantIds.CB_BESS && S.battery.bmsTrip) continue;
                b.tripped = false;
                b.closed = true;
                Emit("Info", UnitForBreaker(b.id), $"{b.id} reset & reclosed");
            }
            S.substation.overloadTimer = 0f;
        }

        public static string UnitForBreaker(string id)
        {
            switch (id)
            {
                case PlantIds.CB_PV: return PlantIds.SOLAR;
                case PlantIds.CB_WIND: return PlantIds.WIND;
                case PlantIds.CB_GEN: return PlantIds.GEN;
                case PlantIds.CB_BESS: return PlantIds.BESS;
                case PlantIds.CB_F1: return PlantIds.F1;
                case PlantIds.CB_F2: return PlantIds.F2;
                case PlantIds.CB_F3: return PlantIds.F3;
                default: return PlantIds.SUB;
            }
        }

        public static string UnitForFault(string code)
        {
            switch (code)
            {
                case PlantIds.FAULT_WT_TRIP: return "WT-2";
                case PlantIds.FAULT_WT_BEARING: return "WT-1";
                case PlantIds.FAULT_PV_INVERTER: return PlantIds.SOLAR;
                case PlantIds.FAULT_BESS_THERMAL: return PlantIds.BESS;
                case PlantIds.FAULT_GEN_FAILSTART: return PlantIds.GEN;
                default: return PlantIds.SUB;
            }
        }
    }
}
