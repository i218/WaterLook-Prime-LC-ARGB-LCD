# WaterLook

A replacement for ASUS's "Prime LC ARGB LCD" app that drives the screen of the **ASUS Prime LC ARGB LCD**
liquid cooler (USB `0B05:1BBE`). The screen protocol is documented in [protocol.md](protocol.md) (in Russian).

- once a second shows CPU or GPU temperature, load and clock on the screen, or alternates between them,
  or shows numbers entered by hand (in the window or through the API);
- turns the screen on and off and switches between its three themes;
- turns the screen off when the PC is locked or goes to sleep, and back on afterwards (can be disabled);
- window, tray icon, autostart; English or Russian interface;
- local HTTP API on 127.0.0.1, protected by keys.

Uses the system `hid.dll`, Windows performance counters, NVML from the NVIDIA driver and, for the CPU temperature,
the [PawnIO](https://pawnio.eu) driver (installed separately). No ASUS libraries are used.

The interface is in English or Russian: **Settings → Language** (also in the tray menu). `Same as Windows`, the default,
picks Russian when Windows is in Russian and English otherwise; the choice applies at once and is stored as
`Language` (`auto`, `ru`, `en`) in `settings.json`. Labels below are quoted from the English interface.

## Build

```powershell
.\build.ps1
```

Only the .NET Framework 4 that ships with Windows is needed. The result is `WaterLook.exe`; settings are kept in
`settings.json` next to it.

## Data sources

| What | Source |
|---|---|
| CPU load and clock | `Processor Information` counters: `% Processor Utility`, `% Processor Performance` × base clock |
| GPU temperature, load and clock | NVML (`nvml.dll` comes with the NVIDIA driver) |
| CPU temperature (AMD Ryzen) | PawnIO driver with its `AMDFamily17.bin` module: SMN register `0x59800` (Tctl) |
| CPU temperature (other) | a register read by an ASUS WMI BIOS method: `ec:0xNN` (RDEC) or `hwm:B:0xNN` (RHWM) |

Windows does not expose the CPU temperature without a driver. The source is set in the window, field "Source"
("Source"): empty means PawnIO, `off` means none, `ec:…` / `hwm:…` is an ASUS WMI register. While no temperature
can be read, the screen shows 0 °C.

### PawnIO

[PawnIO](https://pawnio.eu) is a signed open-source driver, used by LibreHardwareMonitor and FanControl.
By itself it can do nothing: what it may do with the hardware is decided by the module loaded into it. WaterLook
loads the official `AMDFamily17.bin` module ([third_party/PawnIO.Modules](third_party/PawnIO.Modules)) and calls
only its SMN read.

1. Install the driver: `PawnIO_setup.exe` from [namazso/PawnIO.Setup](https://github.com/namazso/PawnIO.Setup/releases).
2. Run WaterLook as administrator: only such a process can open the driver; otherwise the window says
   "PawnIO: administrator rights required". The easiest way is autostart, below.

Tested on a Ryzen 5 9600X: 44 °C idle, 69 °C after 20 s at full load.

### Autostart

The "Start with Windows" checkbox creates a Task Scheduler task named
"WaterLook (&lt;user name&gt;)". Task names are shared by the whole system, so every Windows user gets a task of their own,
and the program touches only a task whose principal is the current user. At that user's logon the task starts `WaterLook.exe /tray` with the highest privileges and no UAC prompt. Only an administrator can
create or delete the task, so changing the checkbox asks for UAC once; if the prompt is declined, the checkbox reverts.
The task has no time limit (by default Task Scheduler kills a task after 72 hours) and normal priority.

When the task exists, WaterLook started by hand without rights does not run itself: it starts the task and shows the
window of the elevated copy. `/notask` turns this off. If the exe has been moved, the program updates the path in the
task on start (UAC). Older autostart methods — an entry under the `Run` registry key and the shared "WaterLook" task of
earlier versions — are removed.

### Several Windows users

With fast user switching several users can be signed in at once, each with their own copy of WaterLook, but there is
only one cooler screen. It is driven only by the copy whose session is on the console (the one at the monitor and
keyboard):

- a copy in a background session leaves the screen alone and closes the device; its window says
  "Another user is using the PC";
- switching users does not turn the screen off: it passes to the next user as it is. A plain lock (Win+L, timeout) still
  turns it off; the decision is made 1.5 s after the lock, which is how a lock is told apart from a user switch;
- a user who comes back gets their own screen state back; on the lock screen it stays off until they sign in again
  (if "Turn the screen off when the PC is locked" is on);
- only the active copy listens on the API port, which is shared by all users: the background copy closes it and the
  active one takes it within 5 s. Keys are per user;
- a Remote Desktop session is not on the console, so a copy there does not drive the screen;
- the theme counter is per copy: if another user changed the theme, use "Correct…";
- settings live next to the exe: two users running the same exe share settings and API keys, and the second one may not
  be allowed to write to the folder. Give each user their own copy in their own folder.

### ASUS WMI

ASUS WMI methods only read, but they also need administrator rights. The
[research/asus-wmi-probe.ps1](research/asus-wmi-probe.ps1) script looks for the register: it samples registers at idle
and under load. On the ASUS TUF GAMING B650-PLUS WIFI no registers can be read this way: of the two instances of the
class, `ATK_0` answers 0xFE to every request and `AsusMbSwInterface_0` answers 0 (dumps in `research/`).

## Custom numbers

The "Manual" mode shows what was entered in the window or sent with `POST /api/manual`. The numbers are
limited to what the screen can show (details in
[protocol.md](protocol.md#как-экран-показывает-числа-проверено-на-устройстве-2026-12-24)):

- temperature: 0–255, and after the point a number 0–255 that the screen prints as is: `45.128`, `200.255`.
  A leading zero after the point cannot be shown (`5.05` is rejected);
- load: an integer 0–100, the screen does not show a fractional part;
- clock: 0–65535 MHz; label: CPU or GPU.

The screen cannot show negative numbers.

## Themes

The device does not report which theme is on the screen and only knows "next" and "previous".
The program counts the steps itself; if the count is off, the "Correct…" button sets which theme is
actually visible.

## The ASUS app

If "Prime LC ARGB LCD" is running too, both programs send data and the screen flips between them; the window warns
about this. The ASUS app is started by the elevated Task Scheduler task "Prime LC ARGB LCD_BootStart". To stop it and
disable its autostart (requires administrator):

```powershell
Stop-ScheduledTask -TaskName 'Prime LC ARGB LCD_BootStart'
Disable-ScheduledTask -TaskName 'Prime LC ARGB LCD_BootStart'
```

## HTTP API

Enabled in the window, listens on `127.0.0.1` only (default port 47371). Every request except `/api/health` needs a key:
`Authorization: Bearer <key>` or `X-Api-Key`. Keys are created in the window ("Keys…") and stored as SHA-256.

| Request | Body | What it does |
|---|---|---|
| `GET /api/health` | — | no key, `{"ok":true}` |
| `GET /api/status` | — | connection, screen, theme, source, latest CPU and GPU readings |
| `POST /api/screen` | `{"on": true}` | turn the screen on or off |
| `POST /api/theme` | `{"theme": 0..2}`, `{"step": "next"}` / `"prev"`, `{"sync": 0..2}` | pick a theme, step, correct the count without sending a command |
| `POST /api/source` | `{"source": "cpu"\|"gpu"\|"alternate"\|"manual", "alternateSeconds": 5}` | what to show |
| `POST /api/manual` | `{"temp": "45.128", "load": 30, "mhz": 4800, "label": "cpu"\|"gpu"}` | show custom numbers; any field may be omitted; switches to `manual` |
| `POST /api/sending` | `{"enabled": false}` | stop or resume sending data |

Screen and theme commands are limited to 5 per 2 seconds, otherwise the answer is 429: the API cannot be used to
flash the screen.

```powershell
$h = @{ Authorization = 'Bearer wl_…' }
Invoke-RestMethod http://127.0.0.1:47371/api/theme -Method Post -Headers $h -ContentType application/json -Body '{"step":"next"}'
```

## License

[BSD 3-Clause](LICENSE). The bundled PawnIO module `third_party/PawnIO.Modules/AMDFamily17.bin` keeps its own
license, LGPL-2.1-or-later ([COPYING](third_party/PawnIO.Modules/COPYING)); the PawnIO driver is not part of this project.
ASUS and Prime are trademarks of ASUSTeK Computer Inc.; this project is not affiliated with or endorsed by ASUS.
