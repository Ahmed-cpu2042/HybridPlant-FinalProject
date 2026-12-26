"""
Train the wind-turbine gearbox Predictive Maintenance model (standard library only).

Two-stage approach used for wind-turbine condition monitoring:

 1. Normal Behaviour Model (NBM), learned from healthy SCADA data:
        expected vibration  = a + b * rotor_rpm
        expected temp rise  = c + d * power_curve(wind_speed)      (per-unit)
 2. Failure classifier (logistic regression) on the deviations from normal:
        vib_excess   = vibration - expected vibration            (mm/s)
        trend        = slope of vib_excess over the last hour     (mm/s per h, >= 0)
        temp_excess  = generator temp rise - expected temp rise   (C)
    label = 1 if the gearbox reaches ISO 10816 zone D (7.1 mm/s) or trips
            within HORIZON hours.

Data: run-to-failure episodes generated with the SCADA process model
(plant_model.py) - random wind / weather / start time, a bearing fault
injected on WT-1, healthy data from WT-2 / WT-3 at the same operating points.
Output: Assets/StreamingAssets/pdm_model.json, loaded by the Unity twin.

    python train_pdm_model.py                 # 60 episodes, ~1 min
    python train_pdm_model.py --episodes 150
"""
import argparse
import json
import math
import os
import random
import time

import plant_model as pm

HORIZON_H = 6.0
EVENT_VIB = 7.1    # ISO 10816 zone D boundary (mm/s)
SAMPLE_S = 300.0   # = PredictiveMaintenance.SampleIntervalSim (5 sim-minutes)
WINDOW = 12        # = PredictiveMaintenance.Window (1 h)
MIN_TREND_N = 6    # = PredictiveMaintenance.MinTrendSamples (30 min before a trend is trusted)
STEP = 30.0        # integration step for data generation


def slope(xs, ys):
    n = len(xs)
    if n < MIN_TREND_N:
        return 0.0
    mx, my = sum(xs) / n, sum(ys) / n
    num = sum((x - mx) * (y - my) for x, y in zip(xs, ys))
    den = sum((x - mx) ** 2 for x in xs)
    return num / den if den > 1e-6 else 0.0


def linfit(xs, ys):
    n = len(xs)
    mx, my = sum(xs) / n, sum(ys) / n
    b = sum((x - mx) * (y - my) for x, y in zip(xs, ys)) / max(1e-9, sum((x - mx) ** 2 for x in xs))
    a = my - b * mx
    ss = sum((y - my) ** 2 for y in ys)
    sr = sum((y - a - b * x) ** 2 for x, y in zip(xs, ys))
    return a, b, 1 - sr / ss if ss > 0 else 0.0


# ----------------------------------------------------------------------------- data generation
def run_episode(rng, faulty):
    """Raw SCADA samples of one episode.
    returns rows [(turbine, t_h, vibration, rpm, temp_rise, expected_pu, faulty_now)], fault?, end time"""
    m = pm.PlantModel()
    S = m.S
    S["weather"] = rng.choice(["Clear", "Clear", "Cloudy"])
    m.set_time_of_day(rng.uniform(0, 24))
    m.advance(3600, STEP)
    if rng.random() < 0.7:
        S["windOverride"] = rng.uniform(6.5, 15.0)
    fault_at = rng.uniform(0.5, 2.0) if faulty else None
    rows, t = [], 0.0
    trip_seen = False
    while t < 18.0:
        m.advance(SAMPLE_S, STEP)
        t += SAMPLE_S / 3600.0
        if fault_at is not None and t >= fault_at and not m.has_fault(pm.FAULT_WT_BEARING):
            m.apply({"cmd": "fault", "target": pm.FAULT_WT_BEARING})
        if rng.random() < 0.03 and S["windOverride"] >= 0:  # occasional wind change
            S["windOverride"] = max(5.0, min(16.0, S["windOverride"] + rng.uniform(-3, 3)))
        for i, tb in enumerate(S["wind"]["turbines"]):
            if tb["state"] == "Tripped":
                if i == 0 and tb["degradation"] > 0.3:
                    rows.append((i, t, 99.0, 0.0, 0.0, 0.0, True))  # trip marker
                    trip_seen = True
                continue
            if tb["rpm"] <= 0.5:
                continue
            expected_pu = pm.wind_power_curve(tb["windSpeed"]) if tb["state"] == "Running" else 0.0
            rows.append((i, t, tb["vibration"], tb["rpm"], tb["genTemp"] - S["ambientTemp"], expected_pu,
                         i == 0 and fault_at is not None and t >= fault_at))
        if trip_seen:
            break
    return rows, fault_at is not None, t


def generate(n, seed):
    rng = random.Random(seed)
    eps = []
    for e in range(n):
        eps.append(run_episode(rng, faulty=rng.random() < 0.85))
        print(f"\r      episode {e + 1}/{n}", end="", flush=True)
    print()
    return eps


# ----------------------------------------------------------------------------- features / labels
def fit_nbm(eps):
    healthy = [r for rows, _, _ in eps for r in rows if not r[6] and r[2] < 50]
    va, vb, vr2 = linfit([r[3] for r in healthy], [r[2] for r in healthy])
    ta, tb, tr2 = linfit([r[5] for r in healthy], [r[4] for r in healthy])
    return {"vib_a": va, "vib_b": vb, "vib_r2": vr2, "temp_a": ta, "temp_b": tb, "temp_r2": tr2, "n": len(healthy)}


def features(eps, nbm):
    out = []
    for rows, faulty, t_end in eps:
        event_t = next((t for (i, t, vib, *_rest) in rows if i == 0 and vib > EVENT_VIB), None)
        X, y = [], []
        hist = {0: ([], []), 1: ([], []), 2: ([], [])}
        for (i, t, vib, rpm, rise, pu, _f) in rows:
            if vib >= 50:  # trip marker
                continue
            vex = vib - (nbm["vib_a"] + nbm["vib_b"] * rpm)
            tex = rise - (nbm["temp_a"] + nbm["temp_b"] * pu)
            hx, hy = hist[i]
            hx.append(t)
            hy.append(vex)
            if len(hx) > WINDOW:
                hx.pop(0)
                hy.pop(0)
            trend = max(0.0, slope(hx, hy))
            if i == 0 and event_t is not None:
                if t >= event_t:
                    continue
                label = 1 if event_t - t <= HORIZON_H else 0
            elif i == 0 and faulty and t > t_end - HORIZON_H:
                continue  # right-censored: degrading but the episode ended -> outcome unknown
            else:
                label = 0
            X.append([vex, trend, tex])
            y.append(label)
        out.append((X, y, event_t))
    return out


# ----------------------------------------------------------------------------- logistic regression
def train_logreg(X, y, iters=600, lr=1.0, l2=1e-3):
    """Projected gradient descent on standardized features. Weights are kept >= 0
    (monotonic constraint): risk must never decrease when a deviation grows."""
    n, k = len(X), len(X[0])
    mu = [sum(r[j] for r in X) / n for j in range(k)]
    sd = [math.sqrt(sum((r[j] - mu[j]) ** 2 for r in X) / n) or 1.0 for j in range(k)]
    Z = [[(r[j] - mu[j]) / sd[j] for j in range(k)] for r in X]
    w, b = [0.0] * k, 0.0
    for _ in range(iters):
        gw, gb = [0.0] * k, 0.0
        for zi, yi in zip(Z, y):
            s = b + sum(wj * xj for wj, xj in zip(w, zi))
            g = 1.0 / (1.0 + math.exp(-max(-30.0, min(30.0, s)))) - yi
            gb += g
            for j in range(k):
                gw[j] += g * zi[j]
        b -= lr * gb / n
        for j in range(k):
            w[j] = max(0.0, w[j] - lr * (gw[j] / n + l2 * w[j]))
    coef = [w[j] / sd[j] for j in range(k)]
    return b - sum(w[j] * mu[j] / sd[j] for j in range(k)), coef


def predict(b, coef, x):
    s = b + sum(c * v for c, v in zip(coef, x))
    return 1.0 / (1.0 + math.exp(-max(-30.0, min(30.0, s))))


def evaluate(b, coef, X, y, thr=0.5):
    tp = fp = tn = fn = 0
    for xi, yi in zip(X, y):
        p = predict(b, coef, xi) >= thr
        tp += p and yi
        fp += p and not yi
        fn += (not p) and yi
        tn += (not p) and not yi
    return (tp + tn) / max(1, len(y)), tp / max(1, tp + fp), tp / max(1, tp + fn), (tp, fp, tn, fn)


def demo_scenario(b, coef, nbm, wind=9.0):
    """Same as the Unity demo: WT-1 bearing fault at constant wind, 1-min steps."""
    m = pm.PlantModel()
    m.set_time_of_day(8)
    m.S["windOverride"] = wind
    m.advance(3600)
    m.apply({"cmd": "fault", "target": pm.FAULT_WT_BEARING})
    hx, hy, marks = [], [], {}
    max_healthy = 0.0
    for minute in range(1, 12 * 60):
        m.advance(60)
        t = minute / 60.0
        S = m.S
        risks = []
        for i, tb in enumerate(S["wind"]["turbines"]):
            vex = tb["vibration"] - (nbm["vib_a"] + nbm["vib_b"] * tb["rpm"])
            pu = pm.wind_power_curve(tb["windSpeed"]) if tb["state"] == "Running" else 0.0
            tex = tb["genTemp"] - S["ambientTemp"] - (nbm["temp_a"] + nbm["temp_b"] * pu)
            if i == 0 and minute % 5 == 0 and tb["rpm"] > 0.5:
                hx.append(t)
                hy.append(vex)
                if len(hx) > WINDOW:
                    hx.pop(0)
                    hy.pop(0)
            risks.append(predict(b, coef, [vex, max(0.0, slope(hx, hy)) if i == 0 else 0.0, tex]))
        max_healthy = max(max_healthy, risks[1], risks[2])
        tb = S["wind"]["turbines"][0]
        for key, cond in (("AI risk > 60%", risks[0] > 0.6), ("ISO zone C 4.5 mm/s", tb["vibration"] > 4.5),
                          ("ISO zone D 7.1 mm/s", tb["vibration"] > 7.1), ("TRIP 11 mm/s", tb["state"] == "Tripped")):
            if cond and key not in marks:
                marks[key] = t
        if tb["state"] == "Tripped":
            break
    return marks, max_healthy


# ----------------------------------------------------------------------------- main
def main():
    here = os.path.dirname(os.path.abspath(__file__))
    ap = argparse.ArgumentParser(description="Train the PdM model (NBM + logistic regression)")
    ap.add_argument("--episodes", type=int, default=60)
    ap.add_argument("--seed", type=int, default=7)
    ap.add_argument("--out", default=os.path.normpath(os.path.join(here, "..", "..", "Assets", "StreamingAssets", "pdm_model.json")))
    a = ap.parse_args()
    t0 = time.time()

    print(f"[1/5] generating {a.episodes} run-to-failure episodes with the plant model ...")
    eps = generate(a.episodes, a.seed)

    print("[2/5] fitting the normal behaviour model on healthy data")
    nbm = fit_nbm(eps)
    print(f"      vibration  = {nbm['vib_a']:.3f} + {nbm['vib_b']:.4f} * rpm            R2 {nbm['vib_r2']:.3f}")
    print(f"      temp rise  = {nbm['temp_a']:.2f} + {nbm['temp_b']:.2f} * P_expected(pu)   R2 {nbm['temp_r2']:.3f}   (n={nbm['n']})")

    data = features(eps, nbm)
    split = int(len(data) * 0.75)
    Xtr = [x for d in data[:split] for x in d[0]]
    ytr = [v for d in data[:split] for v in d[1]]
    Xte = [x for d in data[split:] for x in d[0]]
    yte = [v for d in data[split:] for v in d[1]]
    events = [d[2] for d in data if d[2] is not None]
    print(f"      {len(Xtr)} train / {len(Xte)} test samples, {sum(ytr) + sum(yte)} positive, "
          f"{len(events)} gearbox failures")

    print(f"[3/5] training logistic regression: P(zone D or trip within {HORIZON_H:g} h)")
    b, coef = train_logreg(Xtr, ytr)
    print(f"      z = {b:.3f} + {coef[0]:.3f}*vib_excess + {coef[1]:.3f}*trend + {coef[2]:.4f}*temp_excess")

    print("[4/5] evaluation on held-out episodes")
    acc, prec, rec, (tp, fp, tn, fn) = evaluate(b, coef, Xte, yte)
    healthy = sorted(predict(b, coef, x) for x, v in zip(Xte, yte) if not v)
    print(f"      accuracy {acc:.1%}  precision {prec:.1%}  recall {rec:.1%}   (TP {tp} FP {fp} TN {tn} FN {fn})")
    print(f"      risk on healthy samples: median {healthy[len(healthy) // 2]:.1%}, "
          f"95th pct {healthy[int(len(healthy) * 0.95)]:.1%}, max {healthy[-1]:.1%}")
    marks, max_healthy = demo_scenario(b, coef, nbm)
    print("      demo scenario (WT-1 bearing fault @ 9 m/s), hours after the fault:")
    for k, v in sorted(marks.items(), key=lambda kv: kv[1]):
        print(f"        {k:<22} {v:5.2f} h")
    print(f"        healthy WT-2/WT-3 max risk {max_healthy:.1%}")
    if "AI risk > 60%" in marks and "TRIP 11 mm/s" in marks:
        ai = marks["AI risk > 60%"]
        print(f"      -> AI warns {marks['TRIP 11 mm/s'] - ai:.1f} h before the trip"
              + (f" and {marks['ISO zone C 4.5 mm/s'] - ai:.1f} h before the ISO 10816 zone C limit"
                 if "ISO zone C 4.5 mm/s" in marks else ""))

    model = {
        "intercept": round(b, 5),
        "coef_vibration": round(coef[0], 5),
        "coef_trend": round(coef[1], 5),
        "coef_temp_rise": round(coef[2], 5),
        "nbm_vib_intercept": round(nbm["vib_a"], 5),
        "nbm_vib_per_rpm": round(nbm["vib_b"], 5),
        "nbm_temp_intercept": round(nbm["temp_a"], 4),
        "nbm_temp_per_pu": round(nbm["temp_b"], 4),
        "horizon_hours": HORIZON_H,
        "accuracy": round(acc, 4),
        "precision": round(prec, 4),
        "recall": round(rec, 4),
        "samples": len(Xtr) + len(Xte),
        "trained_by": f"train_pdm_model.py (NBM + logistic regression, {a.episodes} episodes, {time.strftime('%Y-%m-%d')})",
    }
    os.makedirs(os.path.dirname(a.out), exist_ok=True)
    with open(a.out, "w", encoding="utf-8") as f:
        json.dump(model, f, indent=2)
    print(f"[5/5] wrote {a.out}  ({time.time() - t0:.0f} s)")


if __name__ == "__main__":
    main()
