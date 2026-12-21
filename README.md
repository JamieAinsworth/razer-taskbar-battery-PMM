# Razer Viper V4 Pro tray battery widget

Native Windows tray icon (C# / .NET) showing the battery of a Razer Viper V4 Pro over HID while wireless, recalibrated for a smaller replacement cell (e.g. a 150 mAh mod). No web app, no Synapse required.

The icon shows the calibrated percentage (green > 35%, orange ≤ 35%, red ≤ 15%, blue = charging); hover for a tooltip with the calibrated and raw mouse-reported percentage.

## How it reads the battery
Protocol taken from the [OpenMouse](https://github.com/OpenMouse-Project/openmouse) project (`@openmouse/protocol`, Razer V4 driver): VID `0x1532`, PID `0x00E6` (wireless/HyperSpeed dongle) or `0x00E5` (wired); a 90-byte feature report (ID 0) with command class `0x07`, id `0x80` (battery, `byte/255*100`) and `0x84` (charging). The mouse exposes **no voltage**, only a percentage.

## Build / run
Requires the .NET 10 SDK on Windows.

```powershell
dotnet build RazerBattery.slnx -c Release
dotnet test tests\RazerBattery.Tests
dotnet run --project src\RazerBattery.Tray -c Release
```
Close Synapse if the mouse does not respond (it may hold the interface). Right-click the tray icon for refresh, settings, and "Start with Windows". Publish with `dotnet publish src\RazerBattery.Tray -c Release -r win-x64 --self-contained false`.

## Calibration (`settings.json`, created next to the exe on first run)
| Setting | Meaning |
|---|---|
| `stockCapacityMah` / `modCapacityMah` | Stock cell (320) and your mod cell (150). |
| `fullAtReportedPercent` | Reported % when your cell is full (default 100). That reading shows as 100% and lower readings scale proportionally, e.g. set 83 if Synapse tops out at 83%. |
| `scaleToCapacity` | Default `false` (opt-in). The mouse's % is treated as drained against the stock cell, so each point lost is scaled up by stock/mod: `shown = 100 - (100 - reported) × stock / mod` (floor 0). With 320/150 mAh, 90% reported shows 79%, and anything ≤ 53% reported shows 0%. |
| `curve` | Optional extra piecewise-linear `[percent, displayed%]` remap applied after scaling (default `[[0,0],[8,0],[100,100]]`: 0% at or below 8% reported), for fine tuning from your logs. If scaling is off and `curve` is empty, a reserve is derived from the capacity ratio. |
| `smoothingAlpha` | EMA smoothing 0–1; the display also never rises while discharging (until a recharge jump). |
| `stockRuntimeHours` | Hours the stock cell lasts; if > 0 the tooltip shows an estimate scaled by `mod/stock`. |
| `pollSeconds` | How often the battery is read while no rule game is focused (default 60, min 5). |
| `gamePollSeconds` | Battery read interval while a game with a polling-rate rule is focused (default 300; 0 = same as `pollSeconds`). |
| `mousePollingHz` | Default mouse polling rate (1000/2000/4000/8000, also 125/500). `null` = restore the rate the mouse had at startup. Set from the tray menu too. |
| `mouseRateRules` | Per-game mouse polling rates, see below. |
| `logCsv` | Appends `battery-log.csv` (time, raw %, shown %, charging) so you can find where the mouse actually dies and edit `curve` to match. Use "Reload settings" after editing. |

### Mouse polling rate (manual + focus-aware)
Tray menu **Mouse polling rate** lists 1000 / 2000 / 4000 / 8000 Hz with the mouse's current rate checked (read from the mouse at startup). Picking one sets it immediately and saves it as `MousePollingHz`, the default. `MouseRateRules` map game processes to a rate that applies while that process is focused (first match wins), so a listed game overrides the menu choice only while it has focus; switching away returns to the default. The focused window is checked every 2 s and `settings.json` edits are picked up live. `Process` is the exe name without path (case-insensitive, `.exe` optional, `*` wildcards; see Task Manager > Details). The mouse is only contacted when the wanted rate differs from the current one; on failure (asleep, out of range, Synapse busy) the error shows in the menu and it retries every 15 s.
Left-click the tray icon for a Windows 11 style flyout (follows light/dark theme and accent colour, rounded corners) sitting just above the taskbar at the bottom-right showing the calibrated battery % (with raw %, charging state and runtime estimate) and 1000/2000/4000/8000 Hz buttons (current rate highlighted; clicking one applies it immediately and saves it as the default). It closes when it loses focus. Right-click keeps the menu (refresh, settings, startup, exit).

**Choosing games:** use "Configure applications" in the flyout (or right-click > Game rules...) to open a window listing running apps with visible windows (filterable, Refresh to rescan). Select an app, pick a polling rate and press Add rule (or double-click); adding an app that already has a rule updates its rate. Remove rules on the right. Changes are saved to `MouseRateRules` and applied immediately.

**When rules apply (like VibranceGUI):** a rule's rate is set only while that app is the focused (foreground) window. As soon as focus leaves it, the rate from before the game is restored (or `MousePollingHz` if you set one). With no `MousePollingHz` and no game focused, the mouse is never touched. The rules window also has Browse... to add a game by its .exe.


```json
"MousePollingHz": 1000,
"MouseRateRules": [
  { "Process": "cs2", "Hz": 8000 },
  { "Process": "VALORANT*", "Hz": 4000 }
]
```

Protocol (from OpenMouse): read = class `0x00` id `0xC0` (arg `01`, response byte 1 is the code), set = class `0x00` id `0x40` args `01 <code>`; codes 1000=`08`, 2000=`04`, 4000=`02`, 8000=`01`. The app reads the rate back after setting it to verify.

This is a heuristic: the firmware percentage is built for the stock cell and no voltage is available, so tune `curve` from your own discharge logs.

Why scaling is off by default: Razer firmware most likely derives % from cell voltage, which is already independent of capacity, so scaling by 320/150 made the display read far too low (62% reported showed ~20%). Enable it only if your discharge logs show the reported % really drains against 320 mAh.

## Not verified (no mouse available)
HidSharp enumeration/feature-report behavior on Windows, real readings, whether Windows exposes the control interface, and the default curve's accuracy. Build and unit tests (protocol framing, calibration, polling-rate commands and rules) pass. Setting the polling rate on a real Viper V4 Pro (wired vs. dongle, and whether 8000 Hz is accepted on the dongle) is unverified.

> **Wireless note:** if the mouse is asleep or out of range the dongle answers with status 0x04; the tray keeps the last value, shows "mouse asleep" in the tooltip and retries within ~15 s. Move the mouse to wake it. Real wireless readings were not verified on hardware.

## Look and feel

The flyout and game picker follow the Windows light/dark setting with Windows 11 styling: rounded controls, a battery bar, and a segmented 1000/2000/4000/8000 Hz selector. `RazerBattery.Tray.exe --snapshot <dir>` renders both windows to PNGs for visual checks.


## Troubleshooting

HID access is serialised and retried (3 attempts, fresh handle each time). If the mouse is asleep or the link glitches, the tray keeps the last reading and marks the tooltip `stale` instead of showing an error. Underlying errors (with HRESULT) are appended to `hid-errors.log` next to the exe. Exceptions on the UI thread and in the HID worker are logged and the app keeps running; a truly fatal error (e.g. an unhandled exception on another thread, or the process being killed externally) cannot be survived, but `FATAL` is logged when possible, and `start`/`exit` lines show whether the last run ended normally.


## Launching on demand

Run `powershell -ExecutionPolicy Bypass -File scripts\Install-Shortcut.ps1` after a Release build to create `Razer Battery Tray` shortcuts on the Desktop and in the Start Menu (search for it in Start). Pass `-Exe <path>` for a published build. The app is single-instance, so launching it again is harmless.

## Battery profile (stock vs mod cell)

Right-click the tray icon > **Battery profile** > *Stock battery (no calibration)* or *150 mAh mod (calibrated)*. The choice is saved as `batteryProfile` (`Stock` or `Mod`) in `settings.json` and applies immediately. Stock shows exactly the percentage the mouse reports (no remap, curve or smoothing). Stock is also used automatically whenever `modCapacityMah` equals `stockCapacityMah`. Default is `Mod`.

## Flyout position and backdrop

The flyout is placed using the full monitor bounds (not the working area), centred on the tray icon click and clamped to the screen, with `flyoutBottomMargin` pixels (default 60 at 100% scaling, DPI-scaled) above the bottom edge. This keeps it clear of an auto-hidden taskbar or one hidden by a Windhawk mod. The backdrop mimics the Windhawk Windows 11 Start menu styler (`WindhawkBlur BlurAmount=25`, tint `#25323232`): when the flyout opens, the screen behind it is captured, blurred and drawn under a light tint, with translucent white button fills and thin light borders. Because it is self-rendered it works even when Windows' *Transparency effects* setting is off; the blur is a snapshot taken at open time. Light theme uses a lighter tint. `--snapshot <dir>` also writes `fly-live.png`, a real screen capture of the flyout.

While the mouse is charging, the tray icon fills the battery glyph green instead of white.

A balloon notification ("Mouse is fully charged.") appears once per charge when the battery reaches 100%; set "notifyWhenFull": false in settings.json to disable it.
