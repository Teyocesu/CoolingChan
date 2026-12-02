<p align="center">
  <img src="docs/poses.png" alt="Cooling-chan poses" width="820">
</p>

<h1 align="center">Cooling-chan</h1>

<p align="center">Adaptive fan controller and temperature monitor for Acer Nitro / Predator laptops.</p>

<p align="center">
  <a href="https://github.com/Teyocesu/CoolingChan/actions/workflows/ci.yml"><img src="https://github.com/Teyocesu/CoolingChan/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/Teyocesu/CoolingChan/releases/latest"><img src="https://img.shields.io/github/v/release/Teyocesu/CoolingChan" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Teyocesu/CoolingChan" alt="License: MIT"></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-blue" alt="Windows 10 | 11">
</p>

---

## What it does

- **Watches your temperatures all the time.** CPU, GPU and system temperature, both fan speeds (RPM) and CPU load, every 2 seconds.
- **Drives the fans by herself.** Cooling-chan predicts where your temperatures are heading and picks a fan speed before the heat arrives. She jumps to **MAX** when a component nears its throttling limit and slows the fans down gently when things calm down.
- **Learns your laptop.** Every 30 seconds she grades her own decisions and bends her fan curve, adding air where it ran hot and removing noise where it was not needed. What she learns is saved and improves over days.
- **Lives next to your clock.** A mini bar above the taskbar shows her face, CPU/GPU temperatures and fan speed. When she makes a decision, a speech bubble pops up. Optional tray icons show the temperatures as numbers.
- **Explains itself.** Rest the mouse on a section title, a card or an option and a short description appears (English and Spanish).
- **Stays out of the way.** Around **0.2 % of one CPU core and ~18 MB of private memory** while running in the background.

<p align="center">
  <img src="docs/screenshot-dashboard.png" alt="Dashboard" width="760"><br>
  <img src="docs/screenshot-strip-light.png" alt="Taskbar mini bar" width="270">
  <img src="docs/screenshot-strip-dark.png" alt="Taskbar mini bar on a dark taskbar" width="270">
</p>

## Moods

| Sleepy | Happy | Focused | Worried | Panic |
|---|---|---|---|---|
| Idle and cool, quiet fans | Comfortably below target | Near target or heating up fast | Above target | Throttling zone, fans at MAX |

<p align="center"><img src="docs/moods.png" alt="Cooling-chan moods" width="700"></p>

## Control modes

| Mode | Who decides |
|---|---|
| **Cooling-chan** | Her adaptive controller (default) |
| **Auto** | The laptop firmware, same as NitroSense "Auto" |
| **Max** | Both fans at full speed |
| **Manual** | Your own CPU/GPU percentages. If a component hits its limit she still forces MAX as a safety net |

**Laptop mode**: Eco, Quiet, Balanced, Performance and Turbo, the same firmware profiles NitroSense offers. Your choice is applied at startup, so NitroSense is not needed. Changes made with the keyboard mode key or in NitroSense are detected and followed.

**Personalities** set her goals:

| Personality | Target CPU / GPU | Emergency MAX at | Minimum fan |
|---|---|---|---|
| Quiet | 85 °C / 80 °C | 92 °C / 85 °C | 20 % |
| Balanced | 78 °C / 74 °C | 91 °C / 84 °C | 25 % |
| Chill | 70 °C / 67 °C | 90 °C / 83 °C | 35 % |

The limits are tuned for a Ryzen 7 7735HS (throttles at 95 °C) and an RTX 4050 Laptop GPU (drops clocks around 87 °C).

## How the brain works

In short, it is an **adaptive predictive fan controller with an online-learned fan curve**. It does not use a neural network, so it costs almost nothing to run. The full write-up, including the alternatives considered, is in [docs/BRAIN.md](docs/BRAIN.md).

## Supported hardware

Cooling-chan talks to the `AcerGamingFunction` WMI class (`root\WMI`), the same interface NitroSense and PredatorSense use. The bit layouts follow the Linux `acer-wmi` driver and were verified on an **Acer Nitro 17 AN17-41** (Ryzen 7 7735HS, RTX 4050).

| Call | Method | Encoding |
|---|---|---|
| Read a sensor | `GetGamingSysInfo` | input `0x01 \| sensor << 8`, value in output bits 8–23 (CPU temp `0x01`, CPU fan `0x02`, system temp `0x03`, GPU fan `0x06`, GPU temp `0x0A`) |
| Fan mode | `SetGamingFanBehavior` | fan bitmap (CPU `bit0`, GPU `bit3`) in bits 0–15, mode byte in bits 16–23 (CPU bits 1:0, GPU bits 7:6; 1 = auto, 2 = max, 3 = custom) |
| Fan speed | `SetGamingFanSpeed` | fan id (CPU `0x01`, GPU `0x04`) in bits 0–7, percent 0–100 in bits 8–15 |
| Laptop mode | `Get/SetGamingMiscSetting` | setting `0x0B` in bits 0–7, value in bits 8–15 (quiet `0x00`, balanced `0x01`, performance `0x04`, turbo `0x05`, eco `0x06`); setting `0x0A` returns the supported-mode bitmap |

Other Nitro/Predator models that expose the same class will probably work, but they are untested.

## Install and run

Download the latest version from **[Releases](https://github.com/Teyocesu/CoolingChan/releases/latest)**:

| Download | Size | Needs |
|---|---|---|
| `CoolingChan-<version>-win-x64-standalone.zip` | larger | nothing else |
| `CoolingChan-<version>-win-x64.zip` | small | the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |

Unzip it anywhere (for example `%LocalAppData%\Programs\CoolingChan`) and run `CoolingChan.exe`.

Or build it from source (Windows 10/11, [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)):

```powershell
git clone https://github.com/Teyocesu/CoolingChan.git
cd CoolingChan
dotnet run -c Release --project src/CoolingChan
```

- The app needs administrator rights, because the Acer WMI interface only answers elevated processes.
- **Start with Windows** (in the settings, or `CoolingChan.exe --register-startup`) registers two scheduled tasks with highest privileges. One starts Cooling-chan hidden in the tray at logon (on battery too). The other is an on-demand task, so a normal launch, like a desktop shortcut, opens her **without a UAC prompt**.
- Launching her again while she is running just brings up the dashboard.
- `CoolingChan.exe --exit` closes a running instance cleanly (fans back to Auto). It needs no elevation, which is handy for updates.
- **NitroSense key**: with *NitroSense key opens Cooling-chan* on (default), pressing the keyboard's NitroSense key raises Cooling-chan. Acer's service brings the resident NitroSense window to the front; Cooling-chan notices through a foreground-window event, closes that window the normal way and shows itself. Turn the toggle off to use NitroSense again.
- `--demo` runs with simulated sensors. It needs no admin rights or Acer hardware and keeps its data separate.
- `--tray` starts hidden in the tray.

**Close NitroSense** while Cooling-chan is in control. Both apps write to the same interface, and NitroSense may override her settings. She re-applies her settings every 30 seconds. While NitroSense is running, a warning with a **Close it** button appears in the title bar and shuts NitroSense down completely in one click.

## Safety

- When you exit, crash, or Windows shuts down, the fans go back to **Auto** (firmware control).
- If the sensors stop answering three times in a row, she switches to **Auto** and tells you.
- She never picks a fan speed below the personality's minimum. Implausible readings are ignored.
- The firmware's own thermal protection always stays active underneath.

Use at your own risk: this talks to an undocumented vendor interface.

## Project layout

```
src/CoolingChan/
  Hardware/   AcerWmi (WMI calls), CpuLoadMeter, DemoHardware
  Brain/      CoolingBrain (controller + learning), FanCurve, Personality
  Core/       AppController (polling loop), Settings, Strings (EN/ES), StartupTask
  UI/         MainForm (dashboard), TaskbarStrip (mini bar), TrayIcons, ChanRenderer, Theme
  Assets/     icon and character art
tests/CoolingChan.Tests/   unit tests for the brain and fan curve
art/                       original character sheets
```

```powershell
dotnet test
```

## Contributing

Bug reports, hardware reports from other Acer models and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) and the [changelog](CHANGELOG.md). Security problems: please follow [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE) © 2026 Teyocesu

## Credits

- Character art for Cooling-chan was provided by the project owner.
- WMI bit layouts: Linux kernel `acer-wmi` driver and the fan-control patches by Armin Wolf.
