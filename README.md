<p align="center">
  <img src="branding/openbootcamp-icon-256.png" width="132" alt="openbootcamp">
</p>

<h1 align="center">openbootcamp</h1>

<p align="center">
  <b>A free, open-source companion for Intel Macs running Windows.</b><br>
  Fans, TDP Control, Touch Bar Customizations, battery charge limits: the things Apple's Boot Camp never did.
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6?style=flat-square">
  <img alt="Macs" src="https://img.shields.io/badge/Macs-Intel-555?style=flat-square">
  <img alt="No test mode" src="https://img.shields.io/badge/test%20mode-not%20needed-2ea44f?style=flat-square">
  <img alt="License" src="https://img.shields.io/badge/license-MIT-blue?style=flat-square">
</p>

<p align="center">
  <img src="docs/main-window.png" width="340" alt="openbootcamp main window">
  &nbsp;&nbsp;
  <img src="docs/fans-and-power.png" width="470" alt="Fans and power window">
</p>

<p align="center">
  <img src="docs/touch-bar.png" width="900" alt="Touch Bar: default layout, volume slider and function row">
</p>

---

## Why

Apple stopped improving Boot Camp years ago. On Windows, an Intel Mac runs hot or throttled, the fans follow firmware rules you can't change, the Touch Bar is stuck on Apple's fixed layout, the battery charges to 100 % forever, and the Wi-Fi driver on many models drops out until you reboot.

**openbootcamp aims to be the one tool that fixes all of that, on every Intel Mac** — from an old MacBook Air to a 2020 iMac Pro — without test mode, unsigned drivers or an administrator prompt every time you change a setting.

## Features

| | |
|---|---|
| 🌡️ **Fans** | Auto, **Max** and custom **fan curves** on supported hardware. Single-fan Macs get a single curve. Max can run without a recognized CPU sensor. Curve requests full speed at 95 °C. |
| ⚡ **CPU power** | **Quiet / Balanced / Turbo / Custom** presets that set real package power limits (PL1 sustained, PL2 burst). Built from a per-model database of Apple's measured limits and Intel's ratings, with a live watt readout. |
| **Speed Shift EPP** | Set separate plugged-in and battery energy preferences in **Fans and Power → Speed Shift EPP**. Applies to the active Windows power plan on compatible hardware. |
| ⌨️ **Touch Bar** | Custom layouts, per-app layouts, an Fn layer that looks like macOS, animated brightness, keyboard backlight and volume sliders that follow Windows' own settings, app and website keys — shown even on the lock screen. Uses Windows' own USB drivers, so Apple's driver can be restored at any time; if a Windows or Boot Camp update puts Apple's driver back, it repairs itself. |
| 🧯 **ThrottleStop add-on** | Optional: turn off **BD PROCHOT** through a ThrottleStop copy you download. It runs hidden, and every other ThrottleStop feature stays off. See [THROTTLESTOP.md](docs/THROTTLESTOP.md). |
| 🔋 **Battery** | Health, cycle count and a **charge limit** (50–100 %) stored in the SMC on compatible MacBooks with the signed Macs Fan Control SMC driver. |
| 📶 **Wi-Fi recovery** | When the Wi-Fi driver hangs ("adapter is not functioning properly"), the adapter is restarted automatically, rejoined to your last network, and you get a notification instead of a reboot. Repeat failures, restarts that don't take, and failures missed while the service was stopped are retried too. |
| 🧩 **Drivers** | The installer looks up your exact model in Apple's catalog, downloads the matching Boot Camp package, verifies it, and installs only the drivers your hardware is missing. Setup can install Precision Touchpad support on eligible older MacBooks. |
| 🍎 **Startup Disk** | Restart once into macOS, Linux or another installed system, or make one the default (and switch back to Windows at any time). Writes the same NVRAM variables as macOS. Greyed out when there's nothing else to boot. |
| 🖱️ **Trackpad** | macOS-style two-finger click (right click) and force click: press harder for a deeper haptic click and a chosen action (middle click, back, forward, copy…), with Light/Medium/Firm pressure. Works on top of Apple's driver, no extra driver needed. |
| 💡 **Keyboard backlight** | Set the keyboard backlight from the app or the Touch Bar. Like macOS, it can follow the room's light (the ambient light sensor), fades out after a minute without input and comes back at the next touch. |
| 🩺 **Diagnostic report** | **Settings → Diagnostic report** probes the Touch Bar, drivers, firmware and battery, hides serial numbers and names, and opens a prefilled GitHub issue. |
| 🧩 **Drivers** | **Tools → Drivers** lists each part of the Mac with its driver and compares it with Apple's Boot Camp package for the model: missing, generic, older or newer than Apple's. **Install missing drivers** fetches only what's needed; once everything works, **Use Apple's drivers** moves parts on Windows' generic driver (or an older one) to Apple's. |
| 🧰 **Tools** | System check, audio and trackpad helpers, °C / °F / both, and a shortcut to Apple's Boot Camp Control Panel for keyboard and trackpad options. Apple's Boot Camp tray app can be blocked so it doesn't fight over the same settings. |

The app hides hardware-specific cards that do not apply and explains detected limits on unavailable controls.

## Supported Macs

openbootcamp identifies the model from the firmware and adapts to it.

- **T2 Macs (2018–2020)** — Available controls depend on the hardware and installed drivers. Touch Bar controls apply to supported Touch Bar MacBook Pros.
- **Earlier Intel Macs (before 2018)** — Support is preliminary. The model database covers 2012–2020 Intel Macs, and the interface adapts to the hardware. Custom rendering on the 2016–2017 T1 Touch Bar remains research.
- **Macs with a physical esc key** (16-inch 2019, 13-inch 2020) leave esc off the Touch Bar, like macOS.

Developed and tested on a MacBook Pro 13" 2018 (MacBookPro15,2). Reports from other models are very welcome. Touch ID and Windows Hello are separate research work and are outside this release.

## How it works

openbootcamp is a small tray app plus a background service (`T2TouchBar`), so day-to-day changes never ask for administrator rights.

```
 tray app (your session)  ──named pipe──▶  service (LocalSystem)
   panel, Touch Bar editor                   power limits, charge limit,
   fan control                               Touch Bar before sign-in,
                                             Wi-Fi watchdog, resume handling
```

- **Fans and SMC** — talks to the Mac's System Management Controller through the signed Apple SMC driver from Macs Fan Control. T2 Macs use the fan mode keys; older Macs use the force-bits method.
- **CPU power** — writes `MSR_PKG_POWER_LIMIT` (0x610) through [PawnIO](https://github.com/namazso/PawnIO.Setup)'s signed IntelMSR module, reads package energy from 0x611 and the CPU's rated TDP from 0x614, and applies the limits again after sleep. It also reads (never writes) the firmware's memory-mapped limit through the signed IntelMCHBAR module and watches for BD PROCHOT throttling; both show in Tools → System check.
- **Touch Bar** — binds the display to Microsoft's in-box `usbser.sys` and draws frames with Apple's DFR protocol; touch input comes from the HID digitizer and Fn state from Apple's keyboard driver trace.
- **Charge limit** — SMC key `BCLM`.
- **Startup Disk** — writes `efi-boot-next` (once) or `efi-boot-device` (always) to Apple's NVRAM variables, byte-for-byte what Boot Camp and macOS write. The previous default is saved and put back on uninstall.
- **Wi-Fi** — watches the Wi-Fi driver's own event log entries, restarts the adapter through WMI and checks that it comes back.

More detail is in [ROADMAP.md](docs/ROADMAP.md) and [TESTING.md](docs/TESTING.md).

The research behind all of this (device protocols, driver binding, SMC keys, trackpad haptics, and what didn't work) is documented in **[t2-mac-research](https://github.com/jorgechavezxyz/t2-mac-research)**.

## Install

Download `openbootcamp-setup-0.5.7.exe` from the [v0.5.7 release](../../releases/tag/v0.5.7), or build it yourself. Setup includes the app and background service. Optional components depend on your hardware.

- installs any **Apple drivers** your Mac is missing, straight from Apple, verified against Apple's catalog checksum or, for older packages without one, Apple's signature; it skips the download when Apple's package has nothing for your Mac's devices;
- installs the **fan control driver** (one checkbox, on by default): the Macs Fan Control release is downloaded, verified by SHA-256, and removed again, keeping only its signed SMC driver;
- installs PawnIO for CPU power limits;
- optionally starts openbootcamp when you sign in.

Installing over an earlier version keeps your settings, layouts and drivers. When openbootcamp starts it quietly checks for a newer release and shows a notification if there is one; in the app, **Check for updates** downloads, verifies and installs it.

## Build

Needs only Windows 10 or 11 (the C# compiler from .NET Framework 4.8 is built in).

```
Build.cmd                         → ..\openbootcamp.exe
tests\RunTests.cmd                → unit tests (also run by GitHub Actions)
installer\openbootcamp.iss        → setup, with Inno Setup 6.7
```

## Safety

- No test mode, no self-signed drivers. Every driver is signed by Microsoft, Apple or its publisher.
- Every download is pinned to an exact version and checked before it runs.
- The SMC driver can write any SMC key; openbootcamp only writes fan, mode and charge-limit keys, checked against an allowlist.

## License

MIT — see [LICENSE.txt](LICENSE.txt). Third-party components and their licenses are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

openbootcamp is not affiliated with Apple. Boot Camp, Mac and Touch Bar are trademarks of Apple Inc.
