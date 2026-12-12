# Hardware test checklist

Run these checks on the reference MacBookPro15,2 and on each additional model being validated. Record the date, Mac model, Windows build, openbootcamp version and result. See the [README](../README.md#supported-macs) for current compatibility.

Result values: **Pass**, **Fail** (add a note), **Skip** (add the reason).

## Before you start

- [ ] Create a Windows restore point.
- [ ] Record the current CPU power profile, PL1/PL2, Turbo Boost setting and battery charge limit for restoration after testing.
- [ ] Back up `%LOCALAPPDATA%\T2 Control` (layouts, curves, CPU profiles).
- [ ] Keep RPMac or the Boot Camp fan behaviour handy as a reference.
- [ ] Record: Windows build `winver`, display scaling %, openbootcamp version.

## 1. Main window and DPI

| # | Check | Expected | Result |
| --- | --- | --- | --- |
| 1.1 | Start `openbootcamp.exe` at 200 % scaling | Window and text are sharp, not blurry. Nothing is clipped. The window scrolls if it is taller than the screen | |
| 1.2 | Repeat at 100 % and 150 % (sign out and back in after changing scaling) | Same as 1.1 | |
| 1.3 | Open Customize, Curves, Tools, Tools → Trackpad, Tools → Audio, Tools → Startup Disk, About | Every window is sharp, dark and unclipped | |
| 1.4 | Minimize, then click the tray icon | Hides to the tray, then restores | |
| 1.5 | Tab through the main window | Each tile, button, slider and check box shows focus. Space/Enter activate. Arrows move sliders | |

## 2. CPU package power limits

| # | Check | Expected | Result |
| --- | --- | --- | --- |
| 2.1 | With PawnIO IntelMSR available, select Quiet, Balanced and Turbo | Each preset applies its model-specific sustained (PL1) and burst (PL2) limits. Record reported values | |
| 2.2 | Adjust the CPU power slider or set custom limits in Fans and Power | Limits apply within the model-specific range, with PL2 at least PL1 | |
| 2.3 | Observe package watts at idle and under normal CPU load | Live watts update. Record measured watts separately from applied limits | |
| 2.4 | Sleep and resume with a saved power profile | The service reapplies supported package power limits | |
| 2.5 | Save, reload and delete a profile in Fans and Power | Values round-trip and the profile list updates | |
| 2.6 | On compatible hardware, open Fans and Power → Speed Shift EPP, change both values and apply | `powercfg /qh SCHEME_CURRENT SUB_PROCESSOR PERFEPP` reports the requested AC and battery policy values | |

## 3. Fans

Run as administrator if the app asks (**Run as admin**).

| # | Check | Expected | Result |
| --- | --- | --- | --- |
| 3.1 | Set up cooling / Refresh | Both fan RPMs and CPU temperature appear in the headers | |
| 3.2 | Leave Auto-refresh on for 1 minute | Readings update about every 3 s | |
| 3.3 | Select Max | Fans ramp to maximum and live RPM remains available | |
| 3.4 | Select Max, then Auto | Fans return to automatic at once | |
| 3.5 | Select Curve with default curves under load | Live fan speed follows the curve as temperature changes | |
| 3.6 | While Curve runs, edit a curve and Apply Custom Fan Curve | Control restarts with the new curve | |
| 3.7 | While Curve runs, switch to Max | Curve stops and Max takes over | |
| 3.8 | While Curve runs, select Quit | App restores automatic mode, then exits. The support report shows automatic mode after reopening | |
| 3.9 | While Curve runs, end the process in Task Manager | The worker restores automatic mode within about 1 s | |
| 3.10 | While Curve runs, put the Mac to sleep, then wake it | Automatic mode is restored before sleep. Fans behave normally after wake | |
| 3.11 | Repeat 3.10 with hibernate, restart and shutdown | Fans are automatic after each | |
| 3.12 | Curve under sustained load near 95 °C (only if safe to reach) | Curve requests full fan speed at 95 °C | |
| 3.13 | On a supported fan-equipped Mac without a recognized CPU temperature sensor, select Max | Max works and fan RPM remains visible | |

## 4. Touch Bar

| # | Check | Expected | Result |
| --- | --- | --- | --- |
| 4.1 | Move the brightness slider to Off, Dim, Full | The Touch Bar follows. Label updates | |
| 4.2 | Restart the app | The slider shows the current hardware mode | |
| 4.3 | Customize: switch System, F-Keys, Custom | Preview changes. Edits switch to Custom | |
| 4.4 | Click items, drag items onto keys, drag keys to reorder, right-click to clear | Preview matches each action | |
| 4.5 | Apply with the display driver installed | Layout appears on the Touch Bar with icons | |
| 4.6 | Tap each key, including Task View, Search, Show Desktop, Calculator, Screenshot | Each action runs once per tap | |
| 4.7 | Restart Windows, open the app, Apply | Layout persists and works again | |
| 4.8 | Sleep and wake after Apply | Display and touch input still work, or the failure is noted | |
| 4.9 | Import a six-label layout from an older version | Imports into the first six keys | |

## 5. Battery

| # | Check | Expected | Result |
| --- | --- | --- | --- |
| 5.1 | Open the app on battery and on AC | Header shows charge and "On battery" / "Plugged in" / "Charging" | |
| 5.2 | Plug in or unplug while open | Header updates without restarting | |
| 5.3 | Health line | Matches `powercfg /batteryreport` | |
| 5.4 | On a compatible MacBook with the signed SMC driver, set a charge limit and reopen the app | SMC readback matches the selected limit. Restore the previous limit after testing | |

## 6. Other options and Tools

| # | Check | Expected | Result |
| --- | --- | --- | --- |
| 6.1 | Turn on "Start openbootcamp on login", sign out and in | App starts hidden in the tray | |
| 6.2 | Turn it off, sign out and in | App does not start | |
| 6.3 | Tools → System check, Copy report for support | Report fills in and copies | |
| 6.4 | Tools → Copy report for support (with fan control idle) | Shows mode and min/max/target RPM for both fans | |
| 6.5 | Tools → Audio → Test left / Test right | Tone plays from the matching speaker | |

## After testing

- [ ] Restore the original CPU power profile, Turbo Boost setting and battery charge limit.
- [ ] Confirm both fans are in automatic mode in the support report.
- [ ] Record confirmed results with the Mac model, Windows build and app version.
