# Cooling-chan's brain

Cooling-chan is an **adaptive predictive fan controller with an online-learned fan curve**. This document describes what she does every tick, why it was designed this way, and which alternatives were rejected.

Source: [`src/CoolingChan/Brain/CoolingBrain.cs`](../src/CoolingChan/Brain/CoolingBrain.cs), [`FanCurve.cs`](../src/CoolingChan/Brain/FanCurve.cs), [`Personality.cs`](../src/CoolingChan/Brain/Personality.cs).

## Goals

1. Keep CPU and GPU below the temperature where they start throttling, so no performance is lost.
2. Within that, make as little noise as possible, in line with the chosen personality.
3. React to heat **before** it arrives, not after.
4. Never "pump" (fans going up and down every few seconds).
5. Adapt to *this* laptop, *this* cooling pad and *this* room without any manual tuning.
6. Cost close to nothing: no ML runtime, no GPU, no background services.

## The loop (every 2 seconds)

### 1. Observe

- **Exponential moving average** of CPU and GPU temperature (α = 0.35). One noisy sample cannot trigger a reaction.
- **Slope** in °C/min: a least-squares linear regression over the last 15 samples (~30 s). Regression is much less jittery than "current minus previous".
- **CPU load** from `GetSystemTimes`, tracked with a fast (α = 0.4) and a slow (α = 0.05) average.

### 2. Predict

```
predicted = ema + max(slope, slope / 2) × 0.5 min
```

The controller looks ~30 seconds ahead. Falling temperatures count only half, so the fans do not drop eagerly on a momentary dip.

**Feed-forward on load:** when the fast load average jumps more than 15 points above the slow one (a game or compile just started), up to +15 % fan is added right away. The CPU heats up a few seconds after the load, so this gets ahead of it.

### 3. Decide from the learned curve (gain scheduling)

Each fan has a **lookup table**: fan % for 40, 45 … 95 °C. The controller reads it at the *predicted* temperature (linear interpolation). If the real temperature is already above target, it adds a **proportional** correction of 4 % per °C over.

The default curve comes from the personality: the floor at target − 30 °C, ~65 % at target, 100 % at target + 10 °C.

### 4. Smooth (hysteresis and rate limiting)

- **Up:** immediately, if the wanted speed is more than 2 % above the current one.
- **Down:** only when the temperature is not rising (slope ≤ 1.5 °C/min), at most 1–3 % per tick depending on personality.
- **Dead band:** changes smaller than that are ignored.

This asymmetry is what removes pumping. Heat is dangerous and silence is only nice, so going up fast and coming down slowly is the safe default.

### 5. Emergency

She switches to firmware **MAX** when any of these holds:

- a fresh reading reaches the personality's limit (e.g. CPU 91 °C / GPU 84 °C), which triggers MAX in that same tick,
- the smoothed temperature reaches the limit, or
- the prediction overshoots the limit by 2 °C while climbing faster than 10 °C/min.

She leaves MAX only after both components have stayed 6 °C under their limits, with no rising trend, for 12 seconds of fresh observations, and then steps down to 90 %, not straight to the curve. Time spent asleep (a gap in the readings) does not count as calm, and switching mode or personality does not end an emergency early. In **Manual** mode the same emergency still overrides your sliders.

### 6. Learn (every 30 seconds)

She grades the last half-minute for each fan at the current temperature bucket:

| Situation | Lesson |
|---|---|
| More than 2 °C over target and still not cooling | **+3 %** in that bucket (+1.5 % in its neighbours) |
| More than 8 °C under target, cooling or stable, and fans above the floor + 5 % | **−2 %** in that bucket (−1 % in its neighbours) |

After each lesson the curve is clamped to [floor, 100] and forced to be **monotonic**, so a higher temperature never gets a slower fan. She learns more air faster (+3) than she learns quiet (−2), which keeps her biased toward safety. Learning happens **only while she is in control**, and only after a full window (~30 s) of samples taken under her control. In Auto, Max or Manual the temperatures do not reflect her decisions, so those lessons would be wrong, and the window restarts whenever she takes over again.

Curves are stored per personality in `%AppData%\CoolingChan\brain.json`, together with the hours observed, the number of lessons and the hottest temperatures seen.

### 7. Mood and speech

The mood is derived from the state: Panic (emergency), Worried (above target), Focused (within 6 °C of target or heating faster than 6 °C/min), Sleepy (below 52 °C and idle), otherwise Happy. She speaks when:

- the fan speed changes by 10 % or more,
- the mood changes,
- she learns something, or
- an emergency starts or ends.

Ordinary messages are spaced at least 20 seconds apart.

## Alternatives considered

| Option | Why not |
|---|---|
| **Plain fan curve** (what NitroSense "Custom" does) | Purely reactive and with no hysteresis. It pumps around the curve's steps and needs manual tuning per machine. It is kept as the base layer, but made adaptive. |
| **Full PID controller** | Needs tuning per laptop, the thermal lag makes the integral term wind up during load spikes, and the derivative on noisy 1 °C sensors is jumpy. Only the proportional part is used, and prediction replaces the derivative. |
| **Model predictive control** with a fitted thermal model | Fitting a model of heat capacity, fan effect and load is fragile on laptops, where ambient temperature, the cooling pad and dust change constantly. Much more code and CPU for a small gain over a 30 s linear look-ahead. |
| **Neural network / reinforcement learning** | Needs lots of data, explores by making mistakes (with real hardware) and is a black box, so she could not explain *why* in a speech bubble. It would also be far from "extremely light". |
| **Always defer to firmware Auto** | Safe, but it ignores the user's quiet/cool preference and does not react ahead of load. Kept as a mode and as the fallback. |

The chosen design takes the robust pieces of each approach: prediction from MPC, gain scheduling from classic curves, the P term from PID, and online learning, here something like iterative learning control. All of it stays explainable and runs in a few microseconds per tick.

## Missing GPU sensor

While the discrete GPU is powered down its temperature sensor reads nothing (0), and out-of-range or failed GPU readings are treated the same way. Those samples are left out of the GPU trend: GPU learning pauses and the CPU keeps being watched. The GPU fan sits at the floor, plus half of the CPU load kick (at most +7.5 %): on this laptop CPU and GPU share heat pipes, so the GPU fan also helps carry CPU heat when a load spike starts. When the sensor comes back, the GPU trend restarts from the first valid reading, so a GPU waking up at 50 °C is not mistaken for a jump from 0 °C.

## Safety rules

- Fans return to firmware **Auto** on exit, crash, Windows shutdown, or three failed sensor reads in a row. If the firmware refuses that switch, she keeps retrying on every failed read and reports Auto only once it is accepted. A sensor read still in flight during shutdown can no longer send fan commands afterwards.
- While sensors are failing, or a sensor read hangs for longer than three poll intervals (at least 6 s), the dashboard, mini bar and tray show "no data" instead of the last reading. A hung read also triggers a single background attempt to hand the fans to the firmware; attempts never pile up.
- If the fan state can't be confirmed (refused or half-applied writes), the UI shows it as unconfirmed rather than Auto, and learning pauses until writes are accepted again and a full window has passed.
- A gap counts as a pause (sleep) only when it is longer than 30 s or three poll intervals, whichever is larger, so slow polling (up to 60 s) still recovers from MAX.
- If a fan command is only half applied (mode accepted, speed refused), the state is treated as unknown and fully re-applied on the next tick.
- Implausible readings (≤ 0 or > 115 °C) are dropped.
- Speeds never go below the personality's floor.
- The firmware fan mode is re-asserted every 30 s from its last write, even while the percentages keep changing, in case another tool overwrote it. In **Auto** it is sent once and then left alone, so another tool can drive the fans.

## Tests

[`tests/CoolingChan.Tests`](../tests/CoolingChan.Tests) checks:

- the curve stays monotonic and bounded, and interpolates correctly,
- MAX at the limit and recovery afterwards,
- the floor is respected when idle,
- ramping up is fast and ramping down is slow,
- learning happens only when it is enabled.
