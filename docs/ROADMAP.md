# OpenBootCamp roadmap

The current public build is the [v0.4.0 pre-release](https://github.com/jorgechavezxyz/OpenBootCamp/releases/tag/v0.4.0). The reference Mac is the 2018 13-inch MacBook Pro (MacBookPro15,2 / A1989). Support on other Intel Macs is preliminary and depends on the hardware and installed drivers.

See the [README](../README.md#features) for the app overview and the [hardware checklist](TESTING.md) for model-specific testing.

## Released capabilities and next checks

| Area | In v0.4.0 | Next work |
| --- | --- | --- |
| App and Tools | Tray app, redesigned Tools window, system check and copyable support report. Hardware-specific cards adapt to the model. | Validate UI scaling and per-model capability detection. |
| Fans | Auto, Max and Curve on supported hardware. Live readings in Max and Curve. Max can work without a recognized CPU sensor. Curve requests full speed at 95 °C. | Validate fan recovery across sleep, hibernate, sign-out and shutdown on additional models. |
| CPU power | Quiet, Balanced, Turbo and Custom profiles with sustained (PL1) and burst (PL2) package limits through signed PawnIO IntelMSR. Live package watts, model-specific caps and separate AC/battery Speed Shift EPP policies for the active Windows plan. | Verify readback, caps and resume behavior across the expanded Intel Mac database. |
| Touch Bar | Custom layouts, touch input and brightness on supported T2 Touch Bars via Windows inbox USB serial. | Validate sign-in, lock screen, sleep/wake and stock-driver restoration on additional models. |
| Battery | Battery health and cycle count. Compatible MacBooks support a 50–100% SMC charge limit through the signed Macs Fan Control SMC driver. | Verify charge-limit readback and persistence across more MacBooks. |
| Wi-Fi | Event-driven adapter recovery for supported driver failure events. | Validate detection and recovery across adapters. |
| Driver setup and trackpad | Setup can install missing Apple drivers, optional SMC/PawnIO components and Precision Touchpad support on eligible older MacBooks. Tools can back up the current trackpad driver and save a signed candidate. | Validate gestures and sleep/wake, and build a general driver update and rollback flow. |
| Startup Disk | One-time restart into macOS and one-time UEFI startup selection. | Validate on more dual-boot systems. Persistent startup-disk selection remains planned. |
| Audio | Endpoint inspection and left/right channel tests. | Research speaker protection before attempting a replacement driver. |

## Research and future work

- **Touch ID and Windows Hello.** Experimental work on one MacBookPro15,2 has created a Windows-owned Secure Enclave identity that survives a full power-off. Unlocking it and fingerprint enrollment are next. Touch ID is not in any release. The goal is Windows-native fingerprint enrollment and management, persistence across reboots, and Windows Hello authentication without requiring macOS. Preserve Secure Enclave protections and support coexistence with macOS.
- **Undervolting.** Tested on a MacBookPro15,2: the CPU accepts voltage-offset reads but rejects every write, including 0 mV (overclocking mailbox status 0x01), so the voltage controls are locked by firmware. Not planned for T2 Macs. 2013–2015 Macs may still allow it and are untested.
- **Keyboard and trackpad.** Investigate function-key modes, keyboard backlight, Force Touch, haptics and palm rejection. Verify hardware behavior and upstream licenses before adopting a replacement.
- **Driver management.** Extend setup and the existing inventory and backup tools with candidate validation, verified binding and a tested path back to stock Boot Camp.
- **Compatibility.** Record the Mac model, Windows build, app version and results before marking a feature as validated. Prioritize hardware safety, signed upstream components and independently removable modules.

## Signing and distribution

- User-mode app: sign the executable once a code-signing certificate is available.
- Drivers: production release requires Microsoft attestation signing (Windows 10 1607+ and Windows 11 client) or WHQL. Test-signed builds stay development-only.
- Prefer already-signed upstream packages (PawnIO, mac-precision-touchpad) over self-built ones.

## Licensing

Check each upstream license before copying any code, and keep attributions in `third-party/` and the bundled notices.

| Project | License | Notes |
| --- | --- | --- |
| DFRDisplayKm, DFRDisplayKm-UMDF, DFRContentHost, BootCampPerformanceControl | MIT | Already bundled with notices |
| HidSharp | Apache-2.0 | Embedded |
| NAudio | MIT | Embedded |
| PawnIO.Modules (AppleT2Smc) | LGPL-2.1-or-later | Downloaded at runtime, not bundled |
| Linux kernel drivers (hid-apple, appletbdrm, apple-ib-drv, t2 patches) | GPL-2.0 | Reference behaviour only, unless the module itself is GPL |
| LibreHardwareMonitor | MPL-2.0 | File-level copyleft |
| libfsapfs | LGPL-3.0 | Dynamic linking only |
| apfs-fuse, efibootmgr, smcFanControl | GPL-2.0 | Reference only |
| OpenCorePkg | BSD-3-Clause | |
| bless | APSL 2.0 | Reference only |
| Windows-driver-samples | MS-PL | |
| windows-drivers-rs | MIT / Apache-2.0 | |
| mac-precision-touchpad, wellspring-ptp, WinAppleKey, RPMAC, bclm, tiny-dfr, t2-better-audio, bootnext, brigadier, Touch ID projects | **To verify** | Check before reuse |

The "To verify" rows have not been checked yet. Do not treat the other rows as legal advice either. Confirm each one against the repository's LICENSE file at the commit you use.
