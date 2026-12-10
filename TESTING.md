# Hardware test checklist

Run these checks on the MacBook Pro A1989 after any significant change. Record the date, Windows build, T2 Control build and result for each item. Copy confirmed results into the compatibility matrix in [README.md](README.md#hardware-compatibility). An item counts as validated only after it passes here.

Result values: **Pass**, **Fail** (add a note), **Skip** (add the reason).

## Before you start

- [ ] Create a Windows restore point.
- [ ] Note the active power plan's processor limits: `powercfg /q SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX`. You will restore them at the end.
- [ ] Back up `%LOCALAPPDATA%\T2 Control` (layouts, curves, CPU profiles).
- [ ] Keep RPMac or the Boot Camp fan behaviour handy as a reference.
- [ ] Record: Windows build `winver`, display scaling %, T2 Control build date.

## 1. Main window and DPI

| # | Check | Expected | Result |
| --- | --- | --- | --- |
| 1.1 | Start `T2 Control.exe` at 200 % scaling | Window and text are sharp, not blurry. Nothing is clipped. The window scrolls if it is taller than the screen | |
| 1.2 | Repeat at 100 % and 150 % (sign out and back in after changing scaling) | Same as 1.1 | |
| 1.3 | Open Customize, Curves, Tools, Tools → Trackpad, Tools → Audio, Tools → Startup Disk, About | Every window is sharp, dark and unclipped | |
| 1.4 | Minimize, then click the tray icon | Hides to the tray, then restores | |
| 1.5 | Tab through the main window | Each tile, button, slider and check box shows focus. Space/Enter activate. Arrows move sliders | |

## 2. Power modes and CPU limit

| # | Check | Expected | Result |
| --- | --- | --- | --- |
| 2.1 | Select Silent | Status confirms 60 % / 50 %. `powercfg` shows the same values | |
| 2.2 | Select Balanced, Performance, Turbo in turn | Each shows its values (99/99, 100/99, 100/100) and its tile is selected | |
| 2.3 | Drag the CPU slider to 80 on AC power | Plugged-in limit becomes 80. Battery limit is unchanged. Mode shows Custom | |
| 2.4 | Unplug, then drag the slider to 70 | Battery limit becomes 70. Header updates when the power source changes | |
| 2.5 | Change the limit in Windows `powercfg` while the app is open, then pick a preset | The preset applies (the app re-reads and retries once) | |
| 2.6 | Fans and Power: save a profile, reload it, delete it | Values round-trip. The profile list updates | |
| 2.7 | Under 99 %, run a CPU load (for example Cinebench) | Clock stays at or below base frequency (Turbo Boost off) | |

## 3. Fans

Run as administrator if the app asks (**Run as admin**).

| # | Check | Expected | Result |
| --- | --- | --- | --- |
| 3.1 | Set up cooling / Refresh | Both fan RPMs and CPU temperature appear in the headers | |
| 3.2 | Leave Auto-refresh on for 1 minute | Readings update about every 3 s | |
| 3.3 | Select Boost | Fans ramp to maximum, then return to automatic after about 8 s. Fan Mode returns to Auto | |
| 3.4 | Select Boost, then Auto before it ends | Fans return to automatic at once | |
| 3.5 | Select Curve with default curves under load | Fan speed follows temperature. Tools → Fan details shows manual mode | |
| 3.6 | While Curve runs, edit a curve and Apply Custom Fan Curve | Control restarts with the new curve | |
| 3.7 | While Curve runs, switch to Boost | Curve stops, Boost starts | |
| 3.8 | While Curve runs, select Quit | App restores automatic mode, then exits. Fan details (after reopening) shows automatic | |
| 3.9 | While Curve runs, end the process in Task Manager | The worker restores automatic mode within about 1 s | |
| 3.10 | While Curve runs, put the Mac to sleep, then wake it | Automatic mode is restored before sleep. Fans behave normally after wake | |
| 3.11 | Repeat 3.10 with hibernate, restart and shutdown | Fans are automatic after each | |
| 3.12 | Curve under sustained load near 95 °C (only if safe to reach) | Control hands back to Apple at 95 °C | |
| 3.13 | Select Turbo with cooling set up | Fans switch to Boost. Silent switches them back to Auto | |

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
| 5.4 | Charge limit (admin) | Reads the SMC ceiling (100 % expected) | |

## 6. Other options and Tools

| # | Check | Expected | Result |
| --- | --- | --- | --- |
| 6.1 | Turn on "Start T2 Control on login", sign out and in | App starts hidden in the tray | |
| 6.2 | Turn it off, sign out and in | App does not start | |
| 6.3 | Tools → Scan this PC, Copy report | Report fills in and copies | |
| 6.4 | Tools → Fan details (after cooling setup) | Shows mode and min/max/target RPM for both fans | |
| 6.5 | Tools → Audio → Test left / Test right | Tone plays from the matching speaker | |

## After testing

- [ ] Restore the original processor limits noted at the start.
- [ ] Confirm both fans are in automatic mode (Tools → Fan details).
- [ ] Copy confirmed results into the README compatibility matrix with the date and Windows build.
