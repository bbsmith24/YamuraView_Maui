# lapsim: simulated track session for YamuraView

`generate_lap_data.py` writes a simulated session at Road America (full 14-turn course) as a
native hub log plus a matching track map, so lap mode can be looked at without a track day.

```
python tools/lapsim/generate_lap_data.py            # writes into "sample data/"
python tools/lapsim/generate_lap_data.py --help     # laps, seed, GPS/IMU rates, start/finish, output
```

Needs Python 3 and numpy. The same seed always gives the same files.

## Output

- `sample data/RoadAmerica_sim.yl5` (8.3 MB): about 26 minutes, 8 laps: a warm-up lap, 6 hot laps
  (best about 3:03.6, one with a mistake mid-lap), and a cool-down lap that ends coming into
  the pits. It's a Spec-Miata-like car: about 111 mph top speed, 1.2-1.3 g peak lateral and
  braking.
  - Record 0x41 (IMU, 100 Hz): `gX` is lateral g (+ in a right turn), `gY` is longitudinal g
    (+ when accelerating), `gZ` is vertical g (+1 at rest, with road bumps). `GyroX`/`GyroY`/`GyroZ`
    are pitch, roll and yaw rate in deg/s. The frame is X right, Y forward, Z up, so a right turn
    reads negative `GyroZ`.
  - A2D node 0 (0xE0 mask messages, 100 Hz) with the hub's metadata lines (0xE0, CAN id
    0x10) naming and scaling its ports, like a real config.ini. `Throttle` (port A0, 0-100 %)
    is the share of full power the car needs: 0 while braking, lifted for upshifts, blipped
    for downshifts. `Steering` (port A1, ±450° at the wheel, + = right) is wheelbase times
    curvature plus understeer, through a 15:1 rack, with small driver corrections. Both are
    10-bit counts 102-921 (0.5-4.5 V).
  - Record 0x90 (engine, 20 Hz): `RPM` and `Shift` (shift light at 6800, redline 7200), from a
    Miata 5-speed (4.30 final drive, 205/50R15). It upshifts at 7000 rpm and downshifts under
    braking.
  - Record 0x51 (extended GPS, 20 Hz): UTC 2026-07-18 18:05:00 onward, RTK-fixed quality
    (about 2 cm scatter). The format has no altitude field, so there's no altitude.
- `sample data/RoadAmerica_sim.ytm`: a circuit map. It has the centerline as the walk, a
  start/finish line, two sector lines at about 1/3 and 2/3 of the lap, and a note at each
  numbered turn. Timing lines are 70 ft wide.

## Geometry

The centerline is in `road_america_centerline.json`. It's OpenStreetMap `highway=raceway`
ways chained in travel order, with the Kink bypass left out. It measures 4.00 mi; the official
length is 4.048 mi. The start/finish is placed on the front straight beside the middle of the
pit lane. That's approximate: pass `--sf-lat/--sf-lon` to move it.

Map data © OpenStreetMap contributors, ODbL 1.0.
