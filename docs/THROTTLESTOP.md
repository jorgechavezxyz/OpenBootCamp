# ThrottleStop add-on (optional, advanced)

openbootcamp can't change **BD PROCHOT** by itself: the driver it uses for CPU power (PawnIO) doesn't allow that register. If you want that control, openbootcamp can drive one specific copy of [ThrottleStop](https://www.techpowerup.com/download/techpowerup-throttlestop/), the free tool from TechPowerUp. openbootcamp doesn't include ThrottleStop; you download it yourself.

## What it does

- Turns **BD PROCHOT** off (or back on) from openbootcamp. BD PROCHOT is the signal your Mac's power controller sends to slow the CPU, for example with a weak charger or a worn battery.
- Nothing else. openbootcamp writes ThrottleStop's whole settings file, with every other feature at ThrottleStop's own default (off): power limits, Speed Shift, turbo, multipliers, clock modulation, profiles, hotkeys and battery switching. So ThrottleStop never fights openbootcamp's power limits or Speed Shift settings.
- Undervolting isn't offered. Apple's firmware locks it on T2 Macs.

**Only turn off BD PROCHOT if your Mac throttles with a healthy charger and battery.** With it off, a weak charger or worn battery can cause sudden shutdowns under load. To turn it back on, untick it and choose **Apply**, or remove the add-on.

## Setup

1. Download **ThrottleStop 9.7.3** from [TechPowerUp](https://www.techpowerup.com/download/techpowerup-throttlestop/). It must be exactly this version: openbootcamp checks the file's SHA-256 and refuses anything else.
   - Zip SHA-256: `7B5E1A650A845CDAB200BD6A7766D8F56AE458F633A6F2F3DF5A9EC72847098A`
2. Save the zip to your **Desktop** (Downloads works too). You don't need to unzip, rename or run it, and don't change any ThrottleStop settings.
3. In openbootcamp, open **Fans and Power → ThrottleStop add-on… → Set up…**. openbootcamp finds the file on your Desktop or in Downloads and asks to use it. Choose **No** to browse for it instead: you can pick the zip, or `ThrottleStop.exe` if you already unzipped it, from any folder and under any name. Then approve the administrator prompt.
4. openbootcamp checks the file and copies `ThrottleStop.exe` into its own folder (`Program Files\openbootcamp\throttlestop`, which only administrators can change). Only that copy is ever run. ThrottleStop then runs hidden (on a private desktop: no window, no tray icon), and offers to move your download to the Recycle Bin.
5. Tick **Turn off BD PROCHOT** and choose **Apply**.

## Good to know

- ThrottleStop runs hidden, so its own window can't be opened. Each time it starts, openbootcamp rewrites its settings from the template.
- Tested on a MacBook Pro 15,2: with the add-on running, every readable CPU power register and every Windows power-plan setting stayed exactly as openbootcamp set them.
- Close any other copy of ThrottleStop: two copies would fight over the same settings.
- Windows can block ThrottleStop's driver when **Memory integrity** (Core isolation) is on. The add-on then shows "isn't running".
- **Remove** (or uninstalling openbootcamp) turns BD PROCHOT back on first, then stops ThrottleStop and deletes the copy, its settings and the sign-in task. No restart needed.
- openbootcamp's background service starts ThrottleStop when you sign in, restarts it after sleep so BD PROCHOT is applied again, and brings it back within 5 minutes if it ever stops. Before anyone signs in, BD PROCHOT stays at its default (on).
- If the add-on shows "isn't running", choose **Apply** to start it again.
- Updating openbootcamp keeps the add-on and restarts it.
- Setup and Remove log to `%TEMP%\T2Control-TouchBar.log`, which the diagnostic report includes.

ThrottleStop is © TechPowerUp. openbootcamp isn't affiliated with TechPowerUp.
