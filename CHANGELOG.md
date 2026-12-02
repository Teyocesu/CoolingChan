# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses [Semantic Versioning](https://semver.org/).

## [1.1.0] - 2026-12-02

### Added

- Spring-based animations across the dashboard: values glide to new readings, the segmented selectors slide, toggles squash and stretch, buttons fade on hover and tooltips rise into place.
- Cooling-chan's messages now arrive like a chat: a "typing" bubble with bouncing dots grows into the message, the text types itself out without words jumping between lines, and older messages slide up.
- Cooling-chan hops when she speaks, her expression crossfades between moods and her avatar nods while she types.
- The mini bar's speech bubble pops out of her face with a small overshoot, starts as a typing pill, widens into the message and fades out sinking.
- Mini bar numbers roll like an odometer when they change: only the digits that changed move.

### Changed

- Smoother rendering at about 30 fps while animating, at lower CPU than before: static layers are cached, only the regions that change are repainted, and the animation clock stops when nothing is moving.
- The mini bar renders into a persistent DIB section instead of allocating a bitmap per frame.

## [1.0.1] - 2026-12-01

- Added 82 new English and Spanish dialogue lines across 24 situations. Each situation cycles through its lines before repeating.

## [1.0.0] - 2026-12-01

First public release.

### Added

- Adaptive predictive fan controller with an online-learned fan curve per fan and personality ([docs/BRAIN.md](docs/BRAIN.md)).
- Control modes: Cooling-chan, Auto (firmware), Max and Manual. Manual still switches to MAX when a component reaches its limit.
- Personalities: Quiet, Balanced and Chill, each with its own targets, limits and fan floor.
- Laptop mode selector (Eco, Quiet, Balanced, Performance, Turbo) using the firmware profiles NitroSense offers, restored at startup.
- Dashboard with live temperatures, fan RPM, CPU load, 10-minute history, learned curves and a chat feed of her decisions.
- Mini bar above the taskbar with a speech bubble for decisions; it steps aside for fullscreen apps.
- Tray icons with CPU and GPU temperatures.
- Hover descriptions for titles, cards and options (English and Spanish).
- The keyboard's NitroSense key opens Cooling-chan (optional).
- One-click "Close it" button when NitroSense is running.
- Start with Windows and no-UAC launches through two elevated scheduled tasks.
- `--demo` mode with simulated sensors and separate data files, `--exit` for a clean remote shutdown.

### Safety

- Fans return to firmware Auto on exit, crash, Windows shutdown, three failed sensor reads or a hung sensor read.
- A fresh reading at the limit triggers MAX in the same tick; the emergency survives mode changes and sleep.
- Learning pauses while fan writes are refused and only uses samples taken under her own control.
- Stale or missing telemetry and unconfirmed fan states are shown as such, never as current values or Auto.

[1.1.0]: https://github.com/Teyocesu/CoolingChan/releases/tag/v1.1.0
[1.0.1]: https://github.com/Teyocesu/CoolingChan/releases/tag/v1.0.1
[1.0.0]: https://github.com/Teyocesu/CoolingChan/releases/tag/v1.0.0
