# WaterLook

A replacement for ASUS's "Prime LC ARGB LCD" app that drives the screen of the **ASUS Prime LC ARGB LCD**
liquid cooler (USB `0B05:1BBE`).

- once a second shows CPU or GPU temperature, load and clock on the screen, or alternates between them,
  or shows numbers entered by hand (in the window or through the API);
- turns the screen on and off and switches between its three themes;
- turns the screen off when the PC is locked or goes to sleep, and back on afterwards (can be disabled);
- window, tray icon, autostart; English or Russian interface;
- several Windows users: the screen follows the user at the console;
- local HTTP API on 127.0.0.1, protected by keys.

Uses the system `hid.dll`, Windows performance counters, NVML from the NVIDIA driver and, for the CPU temperature,
the [PawnIO](https://pawnio.eu) driver (installed separately). No ASUS software or libraries are needed.

## Quick start

```powershell
.\build.ps1
.\WaterLook.exe
```

Only the .NET Framework 4 that ships with Windows is needed. Settings are kept in `settings.json` next to the exe.

For the CPU temperature on AMD Ryzen install the PawnIO driver (`PawnIO_setup.exe` from
[namazso/PawnIO.Setup](https://github.com/namazso/PawnIO.Setup/releases)) and run WaterLook as administrator;
the easiest way is the "Start with Windows" checkbox, which creates an elevated Task Scheduler task.

If ASUS's "Prime LC ARGB LCD" app is running too, the screen flips between the two programs; the user guide shows how
to stop it.

## Documentation

The documentation is in Russian, in [docs/](docs/README.md) and in the [wiki](../../wiki).

| Page | What it covers |
|---|---|
| [User guide](docs/user-guide.md) | window, tray, data sources, CPU temperature (PawnIO, ASUS WMI), themes, custom numbers, automation, autostart, several Windows users, `settings.json`, troubleshooting |
| [HTTP API](docs/api.md) | keys, security, all commands, errors, examples |
| [Screen and protocol](docs/protocol.md) | USB HID protocol of the screen, how it prints numbers, themes, on-device verification |
| [Code and build](docs/architecture.md) | files and layers, threads, sensors, settings format, build |

## License

[BSD 3-Clause](LICENSE). The bundled PawnIO module `third_party/PawnIO.Modules/AMDFamily17.bin` keeps its own
license, LGPL-2.1-or-later ([COPYING](third_party/PawnIO.Modules/COPYING)); the PawnIO driver is not part of this project.
ASUS and Prime are trademarks of ASUSTeK Computer Inc.; this project is not affiliated with or endorsed by ASUS.
