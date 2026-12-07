#!/usr/bin/env python3
"""
Simulated track session for YamuraView: a native hub log (.yl5) of several laps of a real
road course, plus the matching track map (.ytm) so lap mode can time the laps.

The course centerline comes from a JSON file next to this script (OpenStreetMap geometry; see
road_america_centerline.json). A simple point-mass lap simulation (friction ellipse, power and
drag limited acceleration, braking limit) turns the path's curvature into a speed profile for a
club-racing car (roughly a Spec Miata), with lap-to-lap variation: grip and braking vary per
lap, the line wanders a little, lap 1 is a warm-up, one hot lap has a mistake, the last lap is
a cool-down. The run is then sampled the way the hub logs it:

  record 0x41  IMU accel + gyro, 100 Hz:  gX lateral g (+ right turn), gY longitudinal g
               (+ accelerating), gZ vertical g (+1 at rest), GyroX pitch / GyroY roll /
               GyroZ yaw rate deg/s (right-handed, X right, Y forward, Z up: a right turn
               reads negative GyroZ)
  record 0x51  extended GPS, 20 Hz by default: UTC date/time, lat/lon, course, speed, SIV,
               time of week, horizontal accuracy, fix type, RTK state
  record 0x90  engine, 20 Hz: tach period, RPM, shift light (Miata 5-speed gearing)
  record 0xE0  hub metadata (CAN id 0x10) naming/scaling A2D node 0's ports, then A2D mask
               messages (CAN id 0x30), 100 Hz: Throttle % on port A0, Steering deg on A1
               (+ = right), as 10-bit counts 102-921

The log format has no altitude field, so none is written.

Usage (from the repo root):
  python tools/lapsim/generate_lap_data.py
  python tools/lapsim/generate_lap_data.py --laps 10 --seed 7 --gps-hz 10 --out-dir "sample data"

Requires numpy.
"""

import argparse
import datetime
import json
import math
import os
import struct

import numpy as np

G = 9.80665
M_PER_DEG_LAT = 111320.0     # same constant YamuraView's track-map geometry uses
FT_PER_M = 3.28084
DS = 1.0                     # simulation grid spacing along the path, m
GPS_EPOCH = datetime.datetime(1980, 1, 6, tzinfo=datetime.timezone.utc)
GPS_LEAP_SECONDS = 18

# car: roughly a Spec Miata with driver
CAR_MASS = 1100.0            # kg
CAR_POWER = 70000.0          # W at the wheels
CAR_DRAG = 0.5 * 1.2 * 0.36 * 1.75   # 0.5 rho Cd A, kg/m
CAR_ROLLING = 0.013 * CAR_MASS * G   # N
CAR_VMAX = 56.0              # m/s gearing/rev limit (~125 mph)
MU_LAT = 1.20                # peak lateral g on street-legal race tires
MU_BRAKE = 1.10              # peak braking g
MU_DRIVE = 0.55              # traction-limited forward g (RWD, open-ish diff)

# drivetrain (Miata 5-speed) and steering
GEARS = [3.136, 1.888, 1.330, 1.000, 0.814]
FINAL_DRIVE = 4.30
TIRE_RADIUS = 0.29           # m, 205/50R15
UPSHIFT_RPM = 7000.0
DOWNSHIFT_TARGET_RPM = 6300.0   # downshift while braking once the lower gear lands below this
REDLINE_RPM = 7200.0
SHIFT_LIGHT_RPM = 6800.0
MIN_RPM = 1800.0             # clutch slipping below this
WHEELBASE = 2.265            # m
STEERING_RATIO = 15.0
UNDERSTEER_DEG_PER_G = 1.8   # road-wheel understeer gradient
STEER_FULL_SCALE = 450.0     # steering sensor span, +/- degrees at the wheel

# A2D node 0: the hub's metadata lines name and scale its ports (raw 10-bit counts, 0.5-4.5 V)
A2D_NODE = 0
A2D_METADATA = [
    "ad0.A0=analog, Throttle, %, 102, 921, 0, 100",
    f"ad0.A1=analog, Steering, deg, 102, 921, {-STEER_FULL_SCALE:g}, {STEER_FULL_SCALE:g}",
]


# ----------------------------------------------------------------------------------------------
# geometry helpers
# ----------------------------------------------------------------------------------------------

def to_xy(lat, lon, lat0, lon0):
    cos0 = math.cos(math.radians(lat0))
    return (np.asarray(lon) - lon0) * M_PER_DEG_LAT * cos0, (np.asarray(lat) - lat0) * M_PER_DEG_LAT


def to_latlon(x, y, lat0, lon0):
    cos0 = math.cos(math.radians(lat0))
    return lat0 + np.asarray(y) / M_PER_DEG_LAT, lon0 + np.asarray(x) / (M_PER_DEG_LAT * cos0)


def gauss_kernel(sigma_pts):
    half = max(1, int(4 * sigma_pts))
    k = np.exp(-0.5 * (np.arange(-half, half + 1) / sigma_pts) ** 2)
    return k / k.sum()


def smooth_periodic(a, sigma_pts):
    k = gauss_kernel(sigma_pts)
    half = len(k) // 2
    padded = np.concatenate([a[-half:], a, a[:half]])
    return np.convolve(padded, k, mode="valid")


def smooth(a, sigma_pts):
    k = gauss_kernel(sigma_pts)
    half = len(k) // 2
    padded = np.concatenate([np.full(half, a[0]), a, np.full(half, a[-1])])
    return np.convolve(padded, k, mode="valid")


def smooth_noise(n, sigma_pts, rng):
    """Unit-variance noise with a Gaussian correlation length of sigma_pts samples."""
    a = smooth(rng.standard_normal(n + 8 * int(sigma_pts)), sigma_pts)[4 * int(sigma_pts):][:n]
    return a / (a.std() + 1e-12)


def resample_loop(x, y, ds):
    """Closed polyline -> evenly spaced points (the loop closes from the last point to the first)."""
    xc = np.append(x, x[0])
    yc = np.append(y, y[0])
    seg = np.hypot(np.diff(xc), np.diff(yc))
    s = np.concatenate([[0.0], np.cumsum(seg)])
    length = s[-1]
    s_new = np.arange(0.0, length, ds)
    return np.interp(s_new, s, xc), np.interp(s_new, s, yc), length


def heading_of(x, y):
    """Compass heading of travel (rad, 0 = north, clockwise), unwrapped."""
    dx = np.gradient(x)
    dy = np.gradient(y)
    return np.unwrap(np.arctan2(dx, dy))


# ----------------------------------------------------------------------------------------------
# lap simulation
# ----------------------------------------------------------------------------------------------

def speed_profile(kappa, mu_lat, mu_brake, vcap, v_start, v_end):
    """Forward/backward pass point-mass lap sim on a DS-spaced grid. Arrays are per grid point."""
    n = len(kappa)
    ak = np.maximum(np.abs(kappa), 1e-5)
    vlim = np.minimum(np.sqrt(mu_lat * G / ak), vcap)
    v = vlim.copy()
    v[0] = min(v[0], v_start)
    # forward: acceleration limited by traction left over from cornering, power and drag
    for i in range(n - 1):
        vi = v[i]
        frac = 1.0 - min(1.0, (vi * vi * ak[i] / (mu_lat[i] * G)) ** 2)
        a_trac = MU_DRIVE * G * math.sqrt(frac)
        a_pow = CAR_POWER / (CAR_MASS * max(vi, 5.0))
        a = min(a_trac, a_pow) - (CAR_DRAG * vi * vi + CAR_ROLLING) / CAR_MASS
        v[i + 1] = min(v[i + 1], math.sqrt(max(vi * vi + 2.0 * a * DS, 1.0)))
    # backward: braking limited by traction left over from cornering (drag helps)
    v[-1] = min(v[-1], v_end)
    for i in range(n - 2, -1, -1):
        vn = v[i + 1]
        frac = 1.0 - min(1.0, (vn * vn * ak[i + 1] / (mu_lat[i + 1] * G)) ** 2)
        a = mu_brake[i] * G * math.sqrt(frac) + (CAR_DRAG * vn * vn + CAR_ROLLING) / CAR_MASS
        v[i] = min(v[i], math.sqrt(vn * vn + 2.0 * a * DS))
    return v


# ----------------------------------------------------------------------------------------------
# main
# ----------------------------------------------------------------------------------------------

def main():
    here = os.path.dirname(os.path.abspath(__file__))
    repo = os.path.dirname(os.path.dirname(here))
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--track", default=os.path.join(here, "road_america_centerline.json"))
    ap.add_argument("--laps", type=int, default=8, help="complete laps: warm-up, hot laps, cool-down (min 3)")
    ap.add_argument("--seed", type=int, default=2026)
    ap.add_argument("--imu-hz", type=int, default=100)
    ap.add_argument("--gps-hz", type=int, default=20, help="must divide --imu-hz")
    ap.add_argument("--start", default="2026-07-18T18:05:00Z", help="UTC time of the first sample")
    ap.add_argument("--sf-lat", type=float, help="start/finish latitude (default: beside the pit-lane midpoint)")
    ap.add_argument("--sf-lon", type=float)
    ap.add_argument("--line-width-ft", type=float, default=70.0, help="width of the timing lines in the map")
    ap.add_argument("--out-dir", default=os.path.join(repo, "sample data"))
    ap.add_argument("--name", default="RoadAmerica_sim")
    args = ap.parse_args()
    if args.laps < 3:
        ap.error("--laps must be at least 3")
    if args.imu_hz % args.gps_hz != 0:
        ap.error("--gps-hz must divide --imu-hz")
    if args.imu_hz % 20 != 0:
        ap.error("--imu-hz must be a multiple of 20 (the RPM node's rate)")
    rng = np.random.default_rng(args.seed)

    track = json.load(open(args.track, encoding="utf-8"))
    cl = np.array(track["centerline"], dtype=float)
    lat0, lon0 = float(cl[:, 0].mean()), float(cl[:, 1].mean())
    x0, y0 = to_xy(cl[:, 0], cl[:, 1], lat0, lon0)

    # base centerline: 1 m spacing, smoothed so the OSM polyline corners become real arcs
    bx, by, _ = resample_loop(x0, y0, DS)
    bx = smooth_periodic(bx, 6.0)
    by = smooth_periodic(by, 6.0)
    seg = np.hypot(np.diff(np.append(bx, bx[0])), np.diff(np.append(by, by[0])))
    base_s = np.concatenate([[0.0], np.cumsum(seg)])
    L = base_s[-1]
    bxc, byc = np.append(bx, bx[0]), np.append(by, by[0])

    # start/finish: given, or the centerline point beside the middle of the pit lane
    if args.sf_lat is not None and args.sf_lon is not None:
        sx, sy = to_xy(args.sf_lat, args.sf_lon, lat0, lon0)
    else:
        pit = np.array(track["pitLane"], dtype=float)
        px, py = to_xy(pit[:, 0], pit[:, 1], lat0, lon0)
        pseg = np.hypot(np.diff(px), np.diff(py))
        ps = np.concatenate([[0.0], np.cumsum(pseg)])
        sx, sy = np.interp(ps[-1] / 2, ps, px), np.interp(ps[-1] / 2, ps, py)
    sf_idx = int(np.argmin(np.hypot(bx - sx, by - sy)))
    s_sf = base_s[sf_idx]

    def base_at(s_track):
        """Base centerline position at distance s_track measured from the start/finish line."""
        u = np.mod(np.asarray(s_track) + s_sf, L)
        return np.interp(u, base_s, bxc), np.interp(u, base_s, byc)

    # ---- the session, unrolled: s = 0 at the first start/finish crossing ----
    pre = 500.0     # rolling start this far before the line
    post = 350.0    # after the last crossing, slow down toward pit-in
    s = np.arange(-pre, args.laps * L + post, DS)
    n = len(s)
    lap_of = np.floor(s / L).astype(int)          # -1 before the first crossing, laps-1.. after

    # racing line: wanders up to ~1 m either side of the centerline, varying lap to lap
    cx, cy = base_at(s)
    psi_c = heading_of(cx, cy)
    offset = 0.45 * smooth_noise(n, 60.0, rng)
    x = cx + offset * np.cos(psi_c)               # right-hand normal of travel (sin, cos)
    y = cy - offset * np.sin(psi_c)
    psi = heading_of(x, y)
    kappa = smooth(np.gradient(psi) / DS, 4.0)    # + = turning right

    # grip and braking per lap: 0 = warm-up, laps-1 = cool-down, the rest hot
    mu_lat = np.empty(n)
    mu_brk = np.empty(n)
    vcap = np.full(n, CAR_VMAX)
    hot_laps = list(range(1, args.laps - 1))
    lap_factor = {}
    for k in range(-1, args.laps + 1):
        if k <= 0:
            f, fb = 0.82, 0.80
        elif k >= args.laps - 1:
            f, fb = 0.62, 0.55
        else:
            f = rng.uniform(0.955, 0.995)
            fb = f * rng.uniform(0.95, 1.0)
        lap_factor[k] = (f, fb)
    best = hot_laps[int(rng.integers(len(hot_laps)))]
    lap_factor[best] = (1.0, 1.0)
    for k, (f, fb) in lap_factor.items():
        sel = lap_of == k
        mu_lat[sel] = MU_LAT * f
        mu_brk[sel] = MU_BRAKE * fb
        if k >= args.laps - 1:
            vcap[sel] = 38.0                       # cool-down: no full throttle down the straights
    # corner-to-corner variation within a lap (early/late braking, a bit more or less commitment)
    mu_lat *= 1.0 + 0.02 * smooth_noise(n, 80.0, rng)
    mu_brk *= 1.0 + 0.04 * smooth_noise(n, 120.0, rng)
    # one hot lap with a mistake: overslowed and ran wide at a mid-lap corner
    mistake_lap = next(k for k in reversed(hot_laps) if k != best)
    s_mid = mistake_lap * L + L * 0.55
    win = np.abs(s - s_mid) < 150.0
    mu_lat[win] *= 0.55
    # the run ends coming into pit lane
    v = speed_profile(kappa, mu_lat, mu_brk, vcap, v_start=24.0, v_end=12.0)

    # time along the path
    v_mid = 0.5 * (v[1:] + v[:-1])
    t_path = np.concatenate([[0.0], np.cumsum(DS / v_mid)])
    a_long = np.gradient(v * v / 2.0) / DS        # v dv/ds = dv/dt, m/s^2
    a_long = smooth(a_long, 3.0)

    # ---- sample like the hub: IMU at imu_hz, GPS every gps_hz-th tick ----
    dt = 1.0 / args.imu_hz
    t = np.arange(0.0, t_path[-1], dt)
    m = len(t)
    si = np.interp(t, t_path, s)
    vi = np.interp(t, t_path, v)
    ki = np.interp(si, s, kappa)
    ali = np.interp(si, s, a_long)
    xi = np.interp(si, s, x)
    yi = np.interp(si, s, y)
    psii = np.interp(si, s, psi)

    a_lat = vi * vi * ki                           # m/s^2, + right turn
    yaw = np.degrees(vi * ki)                      # deg/s clockwise
    # IMU: the sensor sees the car's accelerations plus engine/road vibration, a small bias,
    # and the body's pitch/roll motion (roll ~1.6 deg/g, pitch ~1.0 deg/g)
    vib = 0.012 + 0.0004 * vi
    gX = a_lat / G + 0.004 + vib * rng.standard_normal(m) + 0.01 * smooth_noise(m, 3.0, rng)
    gY = ali / G - 0.003 + vib * rng.standard_normal(m) + 0.01 * smooth_noise(m, 3.0, rng)
    bumps = 0.035 * smooth_noise(m, 2.0, rng) * np.clip(vi / 40.0, 0.2, 1.2)
    gZ = 1.0 + bumps + 1.5 * vib * rng.standard_normal(m)
    roll = 1.6 * smooth(a_lat / G, 8.0)
    pitch = -1.0 * smooth(ali / G, 8.0)
    gyro_y = np.gradient(roll) / dt + 0.25 * rng.standard_normal(m) + 0.15
    gyro_x = np.gradient(pitch) / dt + 0.25 * rng.standard_normal(m) - 0.1
    gyro_z = -yaw + 0.3 * rng.standard_normal(m) + 0.2

    # ---- driver and drivetrain: gear, RPM, throttle, steering ----
    wheel_rpm = vi / TIRE_RADIUS * 60.0 / (2.0 * math.pi)
    gear = np.zeros(m, dtype=int)
    rpm = np.zeros(m)
    throttle_cut = np.zeros(m, dtype=bool)        # upshift: throttle lifted
    blip = np.zeros(m, dtype=bool)                # downshift: throttle blipped
    shift_len = int(round(0.15 * args.imu_hz))
    g = next((k for k in range(len(GEARS)) if wheel_rpm[0] * GEARS[k] * FINAL_DRIVE < UPSHIFT_RPM - 500), len(GEARS) - 1)
    last_shift = -10 * args.imu_hz
    for i in range(m):
        r = wheel_rpm[i] * FINAL_DRIVE
        if i - last_shift > shift_len * 2:
            if g < len(GEARS) - 1 and r * GEARS[g] > UPSHIFT_RPM and ali[i] > 0:
                g += 1
                last_shift = i
                throttle_cut[i:i + shift_len] = True
            elif g > 0 and ali[i] < -0.25 * G and r * GEARS[g - 1] < DOWNSHIFT_TARGET_RPM:
                g -= 1
                last_shift = i
                blip[i:i + shift_len] = True
            elif g > 0 and ali[i] >= 0 and r * GEARS[g] < 2500:
                g -= 1                            # bogging (cool-down, pit lane): drop a gear
                last_shift = i
        gear[i] = g
        rpm[i] = max(MIN_RPM, r * GEARS[g])
    rpm = rpm + 15.0 * rng.standard_normal(m)

    # throttle: the fraction of full power the motion needs (0 while braking), lifted for
    # upshifts and blipped for downshifts, smoothed to a driver's foot
    need = (CAR_MASS * ali + CAR_DRAG * vi * vi + CAR_ROLLING) * vi / CAR_POWER
    throttle = np.clip(need, 0.0, 1.0)
    throttle[ali < -0.15 * G] = 0.0
    throttle[throttle_cut] = 0.0
    throttle[blip] = 0.35
    throttle = np.clip(smooth(throttle, 0.04 * args.imu_hz) + 0.004 * rng.standard_normal(m), 0.0, 1.0) * 100.0

    # steering wheel angle: geometric (wheelbase x curvature) plus understeer, times the rack
    # ratio, with the small corrections a driver makes; + = turning right
    road_wheel = np.degrees(WHEELBASE * ki) + UNDERSTEER_DEG_PER_G * a_lat / G
    steering = STEERING_RATIO * road_wheel + 2.5 * smooth_noise(m, 0.3 * args.imu_hz, rng) + 0.3 * rng.standard_normal(m)
    steering = np.clip(steering, -STEER_FULL_SCALE, STEER_FULL_SCALE)

    def to_counts(value, lo, hi):
        return np.clip(np.round(102.0 + (value - lo) / (hi - lo) * (921.0 - 102.0)), 0, 1023).astype(int)

    throttle_raw = to_counts(throttle, 0.0, 100.0)
    steering_raw = to_counts(steering, -STEER_FULL_SCALE, STEER_FULL_SCALE)
    shift_state = np.where(rpm >= REDLINE_RPM, 2, np.where(rpm >= SHIFT_LIGHT_RPM, 1, 0))
    rpm_step = args.imu_hz // 20                  # RPM node reports at 20 Hz

    # GPS: RTK-fixed quality, a couple of cm of scatter
    step = args.imu_hz // args.gps_hz
    gidx = np.arange(0, m, step)
    gx = xi[gidx] + 0.015 * smooth_noise(len(gidx), 5.0, rng) + 0.008 * rng.standard_normal(len(gidx))
    gy = yi[gidx] + 0.015 * smooth_noise(len(gidx), 5.0, rng) + 0.008 * rng.standard_normal(len(gidx))
    glat, glon = to_latlon(gx, gy, lat0, lon0)
    gcourse = np.mod(np.degrees(psii[gidx]) + 0.3 * rng.standard_normal(len(gidx)), 360.0)
    gspeed = np.maximum(vi[gidx] + 0.05 * rng.standard_normal(len(gidx)), 0.0)

    # ---- write the .yl5 ----
    os.makedirs(args.out_dir, exist_ok=True)
    log_path = os.path.join(args.out_dir, args.name + ".yl5")
    start_utc = datetime.datetime.fromisoformat(args.start.replace("Z", "+00:00"))
    hub_ms0 = 184_250                              # hub uptime when logging started
    gps_set = set(gidx.tolist())
    gi = 0
    imu_rec = struct.Struct("<BI6f")
    gps_rec = struct.Struct("<BIHBBBBBiiiiBIIBB")
    rpm_rec = struct.Struct("<BIIHBB")
    a2d_payload = struct.Struct("<IBBBHH")          # timestamp, analog mask, digital mask, bits, A0, A1
    with open(log_path, "wb") as f:
        # hub metadata (0xE0, CAN id 0x10): one config.ini line per configured A2D port
        for line in A2D_METADATA:
            text = line.encode("utf-8")
            f.write(struct.pack("<BBB", 0xE0, 0x10, len(text)) + text)
        for i in range(m):
            ms = hub_ms0 + int(round(t[i] * 1000.0))
            f.write(imu_rec.pack(0x41, ms, gX[i], gY[i], gZ[i], gyro_x[i], gyro_y[i], gyro_z[i]))
            # A2D node mask message (0xE0, CAN id 0x30 + node): ports 0 and 1 analog
            payload = a2d_payload.pack(ms, 0b11, 0, 0, int(throttle_raw[i]), int(steering_raw[i]))
            f.write(struct.pack("<BBB", 0xE0, 0x30 + A2D_NODE, len(payload)) + payload)
            if i % rpm_step == 0:
                # engine node: tach period (us, 2 pulses/rev on a 4-cylinder), rpm, shift light
                period_us = int(30_000_000 / max(rpm[i], 1.0))
                f.write(rpm_rec.pack(0x90, ms, period_us, int(round(rpm[i])), int(shift_state[i]), 0))
            if i in gps_set:
                utc = start_utc + datetime.timedelta(seconds=float(t[i]))
                gps_time = utc + datetime.timedelta(seconds=GPS_LEAP_SECONDS)
                tow_ms = int(round(((gps_time - GPS_EPOCH).total_seconds() % (7 * 86400)) * 1000.0))
                f.write(gps_rec.pack(
                    0x51, ms,
                    utc.year, utc.month, utc.day, utc.hour, utc.minute, utc.second,
                    int(round(glat[gi] * 1e7)), int(round(glon[gi] * 1e7)),
                    int(round(gcourse[gi] * 1e5)), int(round(gspeed[gi] * 1000.0)),
                    int(rng.integers(19, 25)),
                    tow_ms, int(rng.integers(12, 22)), 3, 2))
                gi += 1

    # ---- write the .ytm (same XML TrackMapFile.Write produces) ----
    # walk: one lap of the base centerline every ~4 m, timed from the best lap
    best_sel = lap_of == best
    s_best = s[best_sel] - best * L
    t_best = t_path[best_sel] - t_path[best_sel][0]
    v_best = v[best_sel]
    walk_s = np.arange(0.0, L, 4.0)
    wx, wy = base_at(walk_s)
    wlat, wlon = to_latlon(wx, wy, lat0, lon0)
    wpsi = np.mod(np.degrees(heading_of(np.append(wx, wx[:2]), np.append(wy, wy[:2]))[:len(wx)]), 360.0)
    wt = np.interp(walk_s, s_best, t_best)
    wv = np.interp(walk_s, s_best, v_best)

    base_psi = heading_of(bxc, byc)
    base_kappa = smooth_periodic(np.gradient(base_psi[:-1]) / DS, 4.0)

    def line_at(s_track):
        u = (s_track + s_sf) % L
        j = int(round(u / DS)) % len(bx)
        la, lo = to_latlon(bx[j], by[j], lat0, lon0)
        return float(la), float(lo), float(np.degrees(base_psi[j]) % 360.0)

    def straightest_near(frac, window=400.0):
        cand = np.arange(frac * L - window, frac * L + window, DS)
        k = np.abs(base_kappa[((cand + s_sf) % L / DS).astype(int) % len(bx)])
        return float(cand[int(np.argmin(smooth(k, 30.0)))])

    sector_s = [straightest_near(1.0 / 3.0), straightest_near(2.0 / 3.0)]

    def fmt(v_):
        return repr(float(v_))

    def esc(text):
        return text.replace("&", "&amp;").replace('"', "&quot;").replace("<", "&lt;")

    map_path = os.path.join(args.out_dir, args.name + ".ytm")
    lines = []
    lines.append('<?xml version="1.0" encoding="utf-8" standalone="yes"?>')
    created = start_utc.strftime("%Y-%m-%dT%H:%M:%S.0000000Z")
    lines.append(f'<TrackMap name="{esc(track["name"])} (simulated)" units="feet" sameStartFinish="true" created="{created}">')
    lines.append("  <Walk>")
    for j in range(len(walk_s)):
        lines.append(f'    <P lat="{fmt(wlat[j])}" lon="{fmt(wlon[j])}" t="{fmt(round(wt[j], 3))}" '
                     f'spd="{fmt(round(wv[j], 3))}" crs="{fmt(round(wpsi[j], 2))}" acc="0.02" />')
    lines.append("  </Walk>")
    lines.append("  <Lines>")
    la, lo, hd = line_at(0.0)
    lines.append(f'    <Line type="Start" lat="{fmt(la)}" lon="{fmt(lo)}" heading="{fmt(round(hd, 2))}" width="{fmt(args.line_width_ft)}" />')
    for order, ss in enumerate(sector_s, start=1):
        la, lo, hd = line_at(ss)
        lines.append(f'    <Line type="Sector" lat="{fmt(la)}" lon="{fmt(lo)}" heading="{fmt(round(hd, 2))}" '
                     f'width="{fmt(args.line_width_ft)}" order="{order}" />')
    lines.append("  </Lines>")
    lines.append("  <Notes>")
    for turn in track.get("turns", []):
        lines.append(f'    <Note lat="{fmt(turn["lat"])}" lon="{fmt(turn["lon"])}" text="{esc(turn["label"])}" />')
    lines.append("  </Notes>")
    lines.append("  <Marks />")
    lines.append("  <DrawnLines />")
    lines.append("</TrackMap>")
    with open(map_path, "w", encoding="utf-8", newline="\r\n") as f:
        f.write("\n".join(lines) + "\n")

    # ---- report ----
    print(f"track: {track['name']}  centerline {L:.0f} m ({L / 1609.344:.3f} mi)")
    sf = line_at(0.0)
    print(f"start/finish: {sf[0]:.7f}, {sf[1]:.7f}  heading {sf[2]:.1f}")
    if "pitLane" in track:
        pit = np.array(track["pitLane"], dtype=float)
        px, py = to_xy(pit[:, 0], pit[:, 1], lat0, lon0)
        sfx, sfy = bx[sf_idx], by[sf_idx]
        d_pit = float(np.min(np.hypot(px - sfx, py - sfy)))
        print(f"pit lane is {d_pit:.1f} m from the start/finish point; line half-width {args.line_width_ft / FT_PER_M / 2:.1f} m")
    for order, ss in enumerate(sector_s, start=1):
        print(f"sector {order} line at {ss:.0f} m")
    crossings = np.interp(np.arange(0, args.laps + 1) * L, s, t_path)
    sec_lines = [np.interp(k * L + np.array(sector_s), s, t_path) for k in range(args.laps)]
    for k in range(args.laps):
        lt = crossings[k + 1] - crossings[k]
        sp = sec_lines[k] - crossings[k]
        kind = "warm-up" if k == 0 else "cool-down" if k == args.laps - 1 else "hot"
        tag = "  <- best" if k == best else "  <- mistake" if k == mistake_lap else ""
        lap_v = v[lap_of == k]
        print(f"lap {k + 1}: {int(lt // 60)}:{lt % 60:06.3f}  S1 {sp[0]:.2f}  S2 {sp[1] - sp[0]:.2f}  "
              f"S3 {lt - sp[1]:.2f}  vmax {lap_v.max() * 2.23694:.0f} mph  vmin {lap_v.min() * 2.23694:.0f} mph  ({kind}){tag}")
    print(f"peak lateral {np.abs(a_lat).max() / G:.2f} g, peak braking {-ali.min() / G:.2f} g, "
          f"peak accel {ali.max() / G:.2f} g")
    upshifts = int(np.sum(np.diff(gear) > 0))
    downshifts = int(np.sum(np.diff(gear) < 0))
    print(f"rpm {rpm.min():.0f}-{rpm.max():.0f}, gears {gear.min() + 1}-{gear.max() + 1}, "
          f"{upshifts} upshifts / {downshifts} downshifts, throttle 100% {np.mean(throttle > 99) * 100:.0f}% of the time, "
          f"steering {steering.min():.0f} to {steering.max():.0f} deg")
    print(f"session {t[-1] / 60:.1f} min, {m} IMU records @ {args.imu_hz} Hz, {len(gidx)} GPS records @ {args.gps_hz} Hz")
    print(f"wrote {log_path} ({os.path.getsize(log_path) / 1e6:.1f} MB)")
    print(f"wrote {map_path}")


if __name__ == "__main__":
    main()
