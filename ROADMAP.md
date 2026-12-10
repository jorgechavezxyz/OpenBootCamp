# Roadmap: an open-source Boot Camp alternative for Intel T2 Macs

T2 Control is the first piece of a free, modular replacement for Apple Boot Camp on Intel T2 Macs running Windows 10 22H2 and Windows 11. It runs alongside the Boot Camp drivers and replaces Apple components one at a time, only after each replacement has been validated. The first target is the MacBook Pro A1989 (MacBookPro15,2).

The per-feature test results are in [README.md](README.md#hardware-compatibility). This file covers what is left and in what order.

## Principles

- Reuse and port upstream open-source code before writing new code. Prefer the original maintainer to forks, unless a fork adds something upstream lacks.
- Use user mode and inbox Windows APIs wherever practical. Use kernel drivers only where nothing else works.
- Keep each driver and hardware service a separate, independently removable module.
- Never weaken hardware safety (fan floors, thermal cutoffs, speaker protection, charge limits) or platform security (Secure Boot, Memory Integrity, Secure Enclave).
- A feature counts as working only after hardware validation on a named model and Windows build. Record it in the compatibility matrix.
- Every driver change needs install, uninstall and rollback to stock Boot Camp before it ships.

## Status against the project goals

| Goal | Current state | Main blocker | Primary references |
| --- | --- | --- | --- |
| Control panel and tray | Redesigned UI built. Older UI validated on A1989 | Validate redesign on hardware. Add DPI awareness | — |
| Fans, curves, temperature | Reads, Boost and curves through signed PawnIO module | Sleep/wake recovery and 95 °C cutoff unverified | PawnIO, PawnIO.Modules, RPMAC, smcFanControl, LibreHardwareMonitor |
| Touch Bar | Layout, input and brightness work with a **test-signed** reference DFRDisplayKm build in Test Mode | No production-signed display driver. UMDF/WinUSB paths fail before `GINF` | DFRDisplayKm, DFRDisplayKm-UMDF, tiny-dfr, appletbdrm, apple-ib-drv |
| CPU power | Windows maximum processor state presets and profiles | Package watt limits (PL1/PL2) not implemented | BootCampPerformanceControl |
| Battery | Health read. SMC charge limit read-only | Write needs upstream PawnIO.Modules change and signing | bclm, PawnIO.Modules |
| Keyboard (fn keys, backlight) | Not started. Boot Camp still in use | Choose user-mode HID filter vs. driver | hid-apple.c, WinAppleKey |
| Precision Touchpad | Candidate Microsoft-signed package verified and backed up, not installed | Install/rollback flow and validation | mac-precision-touchpad, wellspring-ptp |
| Force Touch, haptics, palm rejection | Not started | Depends on PTP driver and haptic protocol research | mac-precision-touchpad, t2linux |
| Audio | Endpoint inspection and channel tests | Replacement driver is a large research effort | t2-better-audio, t2linux audio guide |
| Startup Disk / Restart in macOS | BootNext path written, parser tested | Needs a dual-boot test machine. Permanent selection not done | bless, efibootmgr, bootnext, OpenCorePkg, libfsapfs |
| Touch ID / Windows Hello | Not started | Security research. Experimental only | t2-touchid-linux, t2touch, apple-t2-touchid-windows, WBF docs |
| Driver management | PawnIO setup only | No general install/update/rollback module | brigadier, pnputil |
| Sleep / wake / shutdown | Not validated | Needs a test plan per module | t2linux wiki |

## Phases

### Phase 0: Make the base reliable (now)

1. Put the source under version control and tag the pre-redesign state, so every later change can be checked for regressions. **Done:** Git repository in `T2 Control Source`; commit `a207d6f` is the original Codex source and the next commit is the redesign.
2. Validate the redesigned UI on the A1989 with [TESTING.md](TESTING.md) sections 1–6. **Pending hardware run.**
3. Validate fan recovery across sleep, hibernate, shutdown and restart while Boost and Curve are active, and the live 95 °C hand-back (TESTING.md 3.8–3.12). **Pending hardware run.**
4. DPI awareness. **Done:** system-DPI aware, all custom drawing scaled, verified at 200 %. Per-monitor awareness (moving between displays with different scaling) is not implemented. The A1989 internal display does not need it.
5. Repeatable test checklist. **Done:** [TESTING.md](TESTING.md).

### Phase 1: Driver management module (prerequisite for every driver below)

- Detect model, board ID, firmware and currently bound drivers. The inventory scan already does part of this.
- Back up the bound driver package, install the candidate with `pnputil`, verify the binding, and roll back automatically on failure. Trackpad already has backup and candidate download.
- Require explicit confirmation and a restore point before changing any binding.
- Reference: brigadier for fetching Apple's Boot Camp packages when a rollback source is missing.

### Phase 2: Precision Touchpad (lowest risk, highest value)

- The imbushuo `mac-precision-touchpad` release 2105-3979 is Microsoft-signed and matches the A1989 trackpad (USB 05AC:0277, MI_02). No Test Mode needed.
- Ship install and rollback through the Phase 1 module. Validate auto-load after cold boot, sleep/wake, gestures and Boot Camp coexistence.
- Then evaluate wellspring-ptp for features it adds (it currently omits 0277).
- Force Touch, haptics and sensitivity tuning come after, once the PTP driver is stable.

### Phase 3: Keyboard

- Function-key mode, fn-layer mapping and keyboard backlight. Start user-mode through HID feature reports where the interfaces allow it.
- hid-apple.c (GPL-2.0) documents behaviour. Reimplement from the documented behaviour rather than copying its code into the non-GPL app, unless the module is GPL-licensed and kept separate.
- Check WinAppleKey's license and design before reusing it.

### Phase 4: Battery charge limit and CPU package limits

- Send the BCLM write patch (already in `third-party/PawnIO.ChargeLimit`) upstream to PawnIO.Modules. Enable writes in the app only after the upstream module is signed and the A1989 read-back is verified.
- CPU package limits (PL1/PL2): find out whether a signed PawnIO module exposes the RAPL MSR/MMIO writes. Cap values to firmware limits, and restore defaults on exit or crash, the way the fan worker does.

### Phase 5: Production Touch Bar driver

- The only path that works today is a test-signed reference build that needs Test Mode, which the project goals rule out for release.
- Options:
  - Get an attestation-signed build of a DFRDisplayKm derivative through Microsoft Partner Center. Requires an EV code-signing certificate.
  - Find the root cause of the UMDF/WinUSB `GINF` failure. See the README's analysis.
- Keep the user-mode layout host (T2 Control) independent of which display driver ships.

### Phase 6: Startup Disk and Restart in macOS

- Validate the existing BootNext flow on a dual-boot A1989.
- Permanent startup-disk selection: study how `bless` writes `efi-boot-device` and do the same through `SetFirmwareEnvironmentVariableEx`. Never disable Secure Boot or install a third-party bootloader.
- APFS volume naming: evaluate libfsapfs (LGPL-3.0) for read-only label lookup.

### Phase 7: Audio (research)

- Document how the Windows Apple audio driver configures the speaker amplifiers and protection. Compare with t2-better-audio and the t2linux audio guide.
- No replacement driver until speaker protection can be shown to be preserved.

### Phase 8: Touch ID and Windows Hello (experimental research)

- Read-only research first: device enumeration, protocol notes from t2-touchid-linux enrollment research and t2touch docs.
- Any Windows Biometric Framework adapter must keep templates inside the Secure Enclave, require the existing credential to enroll, and stay behind an "experimental" flag until independently reviewed.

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
