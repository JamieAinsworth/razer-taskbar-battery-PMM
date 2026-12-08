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
| `pollSeconds` | Default poll interval (min 5). |
| `pollRules` | Per-app intervals, see below. |
| `logCsv` | Appends `battery-log.csv` (time, raw %, shown %, charging) so you can find where the mouse actually dies and edit `curve` to match. Use "Reload settings" after editing. |

### Focus-aware polling
The tray checks the focused window's process every 2 seconds and uses the first matching rule's interval, otherwise the default `pollSeconds`. You can change that default from the tray menu (**Default poll interval** → 5 s … 10 min); it is saved to `settings.json` and applied immediately. Game rules always override the menu value while the matching process is focused; the menu never edits `PollRules`. Use a long interval for games to keep HID traffic off the mouse during play, or a short one for apps where you want fresher readings. `process` is the exe name without path (case-insensitive, `.exe` optional, `*` wildcards allowed; check Task Manager > Details). Minimum 5 seconds. Editing `settings.json` is picked up automatically within a couple of seconds.

```json
"PollSeconds": 60,
"PollRules": [
  { "Process": "cs2", "PollSeconds": 600 },
  { "Process": "VALORANT*", "PollSeconds": 600 }
]
```

This is a heuristic: the firmware percentage is built for the stock cell and no voltage is available, so tune `curve` from your own discharge logs.

Why scaling is off by default: Razer firmware most likely derives % from cell voltage, which is already independent of capacity, so scaling by 320/150 made the display read far too low (62% reported showed ~20%). Enable it only if your discharge logs show the reported % really drains against 320 mAh.

## Not verified (no mouse available)
HidSharp enumeration/feature-report behavior on Windows, real readings, whether Windows exposes the control interface, and the default curve's accuracy. Build and unit tests (protocol framing, calibration) pass.

> **Wireless note:** if the mouse is asleep or out of range the dongle answers with status 0x04; the tray keeps the last value, shows "mouse asleep" in the tooltip and retries within ~15 s. Move the mouse to wake it. Real wireless readings were not verified on hardware.
