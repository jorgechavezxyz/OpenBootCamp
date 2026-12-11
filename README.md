<p align="center"><img src="branding/openbootcamp-icon-256.png" width="128" alt="openbootcamp"></p>

# openbootcamp

A free, open-source companion for Intel Macs with the Apple T2 chip running Windows — a lighter, more capable alternative to Apple's Boot Camp control panel. Developed and tested on a 2018 MacBook Pro 13" (MacBookPro15,2, A1989) running Windows 10.

**No Test Mode and no custom-signed drivers.** Everything uses drivers that are built into Windows or signed by their publishers.

## Features

- **Compact tray panel** — opens above the notification area, hides to the tray, optional start on sign-in.
- **Power presets** — Quiet, Balanced, Turbo and Custom set real CPU package power limits (PL1 sustained / PL2 burst, in watts), with live CPU power readout. A separate **Turbo Boost** switch.
- **Fans** — Auto, Boost and custom fan curves.
- **Touch Bar** — custom layouts, per-app layers, Fn layer, sliders for brightness and volume, and the layout on the lock screen. Runs on Windows' own USB drivers (`usb.inf`, `usbser.inf`), so Apple's Touch Bar driver can be restored at any time.
- **Battery** — health, cycles and a **charge limit** (50–100 %) stored in the Mac's SMC, so it also applies while the Mac is off or running macOS or Linux.
- **Tools** — hardware report, trackpad, startup disk and audio helpers.

## Install

Download `openbootcamp-setup-<version>.exe` from [Releases](../../releases) and run it. The installer offers:

| Option | What it does |
|---|---|
| Touch Bar setup | Switches the Touch Bar to Windows' built-in drivers and installs the Fn listener. |
| PawnIO | Installs the signed [PawnIO](https://github.com/namazso/PawnIO.Setup) driver, used for fans and CPU power limits. |
| Macs Fan Control (off by default) | Installs the official [Macs Fan Control](https://github.com/crystalidea/macs-fan-control) release as a hidden component. Its signed SMC driver is used **only** to set the battery charge limit. No shortcuts are created and the app is never started; it stays listed in Settings → Apps and can be removed when openbootcamp is uninstalled. |
| Start on sign-in | Starts openbootcamp in the tray. |

Downloads are pinned to exact official releases and verified by SHA-256 before anything runs.

A background service (`T2TouchBar`, display name "openbootcamp Touch Bar") shows the Touch Bar before sign-in and applies power and charge limits, so the app never needs an administrator prompt.

## How it works

- **Touch Bar:** the display interface (config 2, interface 1) is bound to Microsoft's `usbser.sys` and driven with Apple's DFR protocol over the COM port. Fn state comes from the WPP trace of Apple's keyboard driver through a real-time ETW session.
- **CPU power limits:** `MSR_PKG_POWER_LIMIT` (0x610) through PawnIO's signed IntelMSR module. Package power comes from `MSR_PKG_ENERGY_STATUS` (0x611).
- **Charge limit:** SMC key `BCLM`.

Details and measurements are in [ROADMAP.md](ROADMAP.md) and [TESTING.md](TESTING.md).

## Build

Requires Windows with .NET Framework 4.x (included in Windows 10/11).

```
Build.cmd                                 → ..\openbootcamp.exe
installer\openbootcamp.iss (Inno Setup 6.7) → ..\dist\openbootcamp-setup-<version>.exe
```

## Security note

Macs Fan Control's SMC driver lets any local program write any SMC key. openbootcamp installs it only when you opt in, and uses it only for `BCLM`. A narrower alternative — a charge-limit operation in PawnIO's signed AppleT2Smc module — is proposed in `third-party/PawnIO.ChargeLimit`.

## License

MIT — see [LICENSE.txt](LICENSE.txt). Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

openbootcamp is not affiliated with Apple. Boot Camp is a trademark of Apple Inc.
