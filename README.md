# T2 Control

A portable Windows control panel for the 2018 MacBook Pro A1989, part of a longer-term effort toward a free and open-source Boot Camp alternative (see [ROADMAP.md](ROADMAP.md)). Run **T2 Control.exe** on 64-bit Windows. Use `--preview` to explore the UI with hardware queries disabled. Minimize the normal app to the notification area. Click the tray icon to restore it or use its menu to exit. **Other → Start T2 Control on login** adds a per-user Run entry that starts the app in the tray (`--tray`).

## Interface

The December 2026 redesign replaces the tabbed layout with one main window and two secondary windows. Hardware behaviour is unchanged unless noted. The redesigned controls below are **implemented but not yet validated on hardware**.

- **Main window.** Power Mode tiles, Fan Mode tiles, a CPU Power Limit slider, Touch Bar brightness and **Customize**, Battery, Other options, and **About / Tools / Quit**.
- **Power Mode.** Each preset writes the maximum processor state of the active Windows power plan (plugged in / on battery): Silent 60/50 %, Balanced 99/99 % (Turbo Boost off), Performance 100/99 %, Turbo 100/100 %. Turbo also starts fan Boost when cooling is set up. Silent returns fans to Auto. Values that match no preset show as **Custom**, which opens Fans and Power. These are processor-state percentages, not package watt limits.
- **CPU Power Limit.** Sets the maximum processor state for the power source in use.
- **Fan Mode.** **Auto** restores firmware control. **Boost** and **Curve** start the existing fan worker. **Curves** opens Fans and Power.
- **Fans and Power** (`--fans-power`). Power behaviour preset, plugged-in and battery sliders, saved CPU profiles, and draggable Fan 1 / Fan 2 curves. Curves now persist in `%LOCALAPPDATA%\T2 Control\FanCurves.txt`.
- **Touch Bar Customization** (`--touch-bar`). Eight keys with System, F-Keys and Custom layouts. Click or drag items onto keys, drag keys to reorder, and right-click a key to clear it. **Apply** saves the layout, sends it to the display when the DFRDisplayKm interface exists, and enables touch input. New actions: Task View, Search, Show Desktop, Calculator and Screenshot. Six-label layout files from earlier versions still import.
- **Touch Bar brightness.** The slider maps to the HID modes Off, Dim and Full. The current mode is read when the app starts.
- **Tools** (`--tools`). The former Diagnostics page: inventory scan and report, Fan details, Trackpad (`--trackpad`), Startup Disk and Audio (`--audio`).
- **Display scaling.** The app is system-DPI aware and renders sharply at the scaling set when it starts. Verified visually at 200 % on the A1989, including the Trackpad and Audio dialogs with live data. Other scaling levels and Startup Disk are listed in [TESTING.md](TESTING.md).

## Cooling

Select **Set up cooling** under Fan Mode while connected to the internet. The app downloads and verifies the signed Apple T2 module from [PawnIO.Modules 0.2.12](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12) and stores it in the user's local app data.

If the PawnIO device is missing, the app downloads and launches the official [PawnIO 2.2.0 installer](https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0). Approve the Windows prompt and follow the installer's prompts. If PawnIO requires administrator access for readings, select **Run as admin** to reopen the app elevated and read the fans. If setup reports that Windows needs a restart, restart and select **Set up cooling** again.

After setup the app reads both fans and a CPU temperature sensor when available. Select **Refresh** to update the temperature and fan speeds shown in the Power Mode and Fan Mode headers. **Other → Auto-refresh fan readings** samples every three seconds after the first successful read. **Tools → Fan details** shows the control mode and SMC-reported minimum, maximum and target RPM for each fan. The A1989 test returned CPU PECI (TCXC). Sensor keys were cross-checked against [RPMac](https://github.com/golirt1/RPMAC/blob/38f1c28efa5bfe4316cb147367e7506c0a8ab0c9/src/gui/Smc.cs). On the reference Mac, **Boost** requests both firmware-reported maximums for eight seconds. Selecting **Auto** returns control sooner. The boost requires both fans to start in automatic mode and verifies the target and restored mode through SMC readback. A normal close or suspend notification requests cancellation. The separate boost worker also detects the control panel process exiting and restores both fans. On the A1989, terminating a dedicated control panel test process restored both automatic mode flags in under one second. If both processes are terminated, this recovery path cannot run. Sleep/wake recovery remains unverified. Select **Curves** to open Fans and Power and drag the chart points of each fan. **Apply Custom Fan Curve** saves both curves and, when cooling is set up, starts temperature-based manual control. Select **Auto** to restore automatic mode. Curves must rise or stay level. Percentage points scale across the firmware RPM range for each fan, with a floor at its initial automatic target. The worker recalculates targets every two seconds and hands control back to Apple if CPU PECI becomes unavailable, reaches 95 °C, or the SMC reports a fan-control problem.

The compact layout and stacked fan charts are inspired by [G-Helper](https://github.com/seerge/g-helper). The signed AppleT2Smc module is by golirt1 and is distributed under LGPL-2.1-or-later. The driver and module are separate dependencies downloaded directly from their upstream releases.

## Touch Bar

Select **Touch Bar → Customize** to arrange eight keys (see Interface above). Available bindings include Esc, F1–F12, volume, media keys, Task View, Search, Show Desktop, Calculator and Screenshot. Use **Export** to keep a named setup and **Import** to open it later. **Apply** stores the layout under local app data in the T2 Control folder. Empty keys are not drawn.

After sending a layout, T2 Control tries to open the Apple Touch Bar digitizer and maps a new touch to the corresponding tile. It uses the bindings from the last layout sent. Clearing the display or exiting T2 Control stops touch handling. Physical touch input has not been validated.

Digitizer discovery and report mapping follow [DFRContentHost](https://github.com/imbushuo/DFRContentHost/tree/9d9d471274229684ba63c58b32c95b92f7e0176d) (MIT). The executable embeds HidSharp 2.1.0 (Apache-2.0). The source bundle and embedded notices include the respective licenses.

**Apply** looks for the DFRDisplayKm device interface. When found, it sends a complete 2170 × 60 framebuffer with icon keys. The redesign removed the separate **Clear display** command. Preview mode disables saving and hardware access.

The brightness slider uses the Touch Bar's separate Apple HID brightness interface. The Full and Dim modes were confirmed by device readback on the A1989 with the stock Boot Camp driver. The Off position is untested. Changes apply once, so Boot Camp can still change brightness on input or idle.

The preferred development candidate is the MIT-licensed [DFRDisplayKm-UMDF port](https://github.com/awalol/DFRDisplayKm-UMDF/tree/3d0bc3a62715b8188b12bc6498228cb0065911bb). Its source archive is included. The port preserves the display interface used by T2 Control and runs its custom driver code in user mode. The upstream test package uses publisher certificate trust and requires A1989 validation, including the Apple USB composite parent configuration. The source bundle also includes the original MIT-licensed DFRDisplayKm source from commit [360a53fcf33e291d8047fd888d0ecc2b16d86e7b](https://github.com/imbushuo/DFRDisplayKm/tree/360a53fcf33e291d8047fd888d0ecc2b16d86e7b). Its archive contains the Visual Studio solution, INF, sample userspace code, and license. Build the driver separately with a compatible Visual Studio and Windows Driver Kit. The T2 Control app build does not build or install a driver. A separate x64 development-signed UMDF package was built and passed the nine upstream protocol tests. Windows publisher trust and on-device binding are pending.

On the A1989, Windows reports the Apple Touch Bar HID device and exposes no DFRDisplayKm interface. Hardware validation requires a signed driver binding for the Touch Bar on a test system. Physical rendering, touch input, cold boot, sleep/wake, and restore to Boot Camp mode are pending.

The app source bundle includes a supplemental portable driver build script. Place **Build-DFR-Portable.ps1** in the extracted UMDF repository’s **tools** directory. Run it with the SDK/WDK kit root, kit directory version, and LLVM C runtime headers. The SDK/WDK and LLVM executables are build prerequisites. Use the upstream build script when the WPP templates are available.

The startup investigation also tested a documented USB client contract and added Application event logs (provider T2ControlDFR). On the A1989, the UMDF display failed opening the USB target with NTSTATUS 0xC0000001. The inbox WinUSB alternative started and enumerated bulk endpoints 0x82 and 0x01, but its first GINF write failed with Win32 error 998. Native C synchronous and overlapped probes reproduced that result. The Apple parent binding was restored to oem41.inf, and Windows reported a restart requirement. Both candidate packages remain development builds. The sources for the modified UMDF driver, WinUSB INF and native probes are under third-party/DFR-startup.

After a restart, the Apple driver and both stock HID collections were present and the stock controls worked. Switching to WinUSB again reproduced error 998. A separate live test removed the AppleDFR lower filter from the Touch Bar device before switching to the composite parent and reproduced the same error. Windows USB controller tracing recorded the bulk request completing with NTSTATUS 0xC0000005 on the Apple USB Virtual Host Controller path. The underlying cause is still open. The Apple driver and filter registration were restored; Windows reported that a restart was required to finish the rollback. Both experimental tests switched the USB configuration after Windows had started.

The WinUSB host expects a 65-byte GINF reply, as defined by both the packed DFRDisplay information struct and Linux appletbdrm. The transport failure occurs before that reply can be read.

A read-only USB hub query on the A1989 confirmed the stock driver selects USB configuration 1, which has a single HID interface and one interrupt endpoint. Configuration 2 has a digitizer interface and a separate display interface with the expected bulk endpoints. Windows does not expose the display interface in configuration 1. USB configuration selection happens at the device driver level.

Booting the A1989 with the composite parent and WinUSB already bound selected configuration 2 and exposed the expected interfaces. The first display request still failed with Win32 998. Resetting the bulk-out pipe succeeded, but the next write failed with the same error.

The source bundle includes a kernel-mode development driver under `third-party/DFR-KMDF`. Its build script accepts the WDK, SDK, and LLVM tool directories and produces the x64 driver. It reuses the DFRDisplayKm display interface and allocates nonpaged buffers for USB transfers. Windows accepted the test-signed package but reported Device Manager Code 39 and NTSTATUS `0xC0000018` during load, before the app could send a frame. The on-device implementation remains experimental. The Apple driver and previous boot signing setting were restored in configuration. Windows requested a restart to finish applying the rollback.

During restart testing, Windows logged Broadcom Wi-Fi association failures and later a successful connection. The relationship to the Touch Bar testing is unconfirmed.

### Linux and firmware comparison

The reference A1989 reports system firmware `2103.160.2.0.0`, iBridge `24.16.6005.0.0` (bridgeOS build `24P6005`), Touch Bar USB revision `02.01`, and Windows `AppleUSBVHCI.sys` version `6.1.7800.11`. This firmware still advertises configuration 2 with the same bulk endpoints used by Linux. Apple’s public Sequoia notes do not identify a Touch Bar USB protocol change. A Linux issue from a different T2 Mac reports the same firmware and a USB controller problem during suspend and resume. It does not establish the cause of this Mac’s Windows failure. [Firmware catalog](https://ipsw.me/iBridge2%2C5/) · [Apple Sequoia release notes](https://support.apple.com/en-us/120283) · [Same-firmware Linux report](https://github.com/t2linux/T2-Debian-and-Ubuntu-Kernel/issues/215)

Linux splits the implementation between the virtual USB controller in `t2bce`, the upstream `appletbdrm` display driver, the HID digitizer, and the `tiny-dfr` layout daemon. In `tiny-dfr` 0.3.8 the USB rule transitions configuration 1 through 0 to 2 and the service waits for the DRM device. The kernel display driver still sends `GINF`, then `REDY`, then frame updates and verifies the frame acknowledgement. The first Windows test write fails before the device returns display information. A June 2026 Linux report also describes a failure at the first display request, with a different error and successful recovery after reinitializing the virtual USB path. Compare startup enumeration against live rebinding before changing the framebuffer protocol. [Linux driver](https://github.com/torvalds/linux/blob/master/drivers/gpu/drm/tiny/appletbdrm.c) · [tiny-dfr 0.3.8 USB rule](https://github.com/AsahiLinux/tiny-dfr/blob/a79f2f43e6c6a9b855968e54eb243c20642ebc89/etc/udev/rules.d/99-touchbar-tiny-dfr.rules) · [Linux startup report](https://github.com/t2linux/wiki/issues/729)

For custom layouts, `tiny-dfr` keeps function and media layers in user space, with per-button labels or icons, relative widths, key combinations, and widgets. The November 2026 Windows UMDF source already bundled here was the head of that project at the time of comparison. The contemporary MacBook-TouchBar-Windows host still uses the DFRDisplayKm framebuffer interface and ships an INF dated 2021. [Layout configuration](https://github.com/AsahiLinux/tiny-dfr/blob/a79f2f43e6c6a9b855968e54eb243c20642ebc89/share/tiny-dfr/config.toml) · [Windows UMDF source](https://github.com/awalol/DFRDisplayKm-UMDF/commit/3d0bc3a62715b8188b12bc6498228cb0065911bb) · [Windows host driver INF](https://github.com/Gleb200/MacBook-TouchBar-Windows/blob/1c722bba3ef0f03e4a62e952bc667186fc405a2c/Driver/DFRDisplayKm.inf)

### Windows startup failure analysis

The upstream v2.0.0 ZIP matches the hash published on GitHub, and its eight extracted files match the package manifest. The three UMDF DLLs used on the A1989 have different executable-section hashes from the published DLL. Even the staged package labeled v2.0.0 was a local build. The upstream release itself has no A1989 hardware result. Its README lists compilation, protocol regression tests, and catalog generation as verified, with real T1/T2 hardware and post-install display output still unverified. [Release](https://github.com/awalol/DFRDisplayKm-UMDF/releases/tag/v2.0.0) · [Upstream validation scope](https://github.com/awalol/DFRDisplayKm-UMDF/tree/3d0bc3a62715b8188b12bc6498228cb0065911bb#validation-coverage)

| Path | Verified failure boundary | Open question |
|---|---|---|
| DFRDisplayKm-UMDF rebuilds | The reflector loaded, the driver created the WDF device and its queue, and USB target creation failed with Code 10 / `0xC0000001`. No display-protocol command was sent. | Which channel-open, descriptor, or interface-creation step returned the error? |
| WinUSB | The app opened configuration 2, interface `MI_01`, and found the two expected bulk pipes. Native and managed callers both failed to send the initial 32-byte `GINF` message. A correlated submit/completion pair in the UCX trace returned `0xC0000005` in 16.7 µs. | Which component in the Windows USB controller path produced or propagated the failure? The trace does not show delivery to firmware. |
| T2 Control KMDF prototype | Windows logged Code 39 / `0xC0000018`, a separate image-load failure. Memory Integrity was active. No USB test ran through this driver. | What image-load condition caused the failure? Inf2Cat success and a valid test signature do not answer that. |

Microsoft documents `UmdfDispatcher=NativeUSB` for UMDF 2.15+. Its public WDF implementation opens a reflector USB side channel and makes descriptor requests inside USB target creation. The UMDF implementation in that source does not use the USB contract-version parameter, consistent with the identical result from local builds using 0 and `0x602`. The public implementation is a guide to the internal steps. A trace from the installed Windows build is still needed to distinguish them. [WDF INF directives](https://learn.microsoft.com/en-us/windows-hardware/drivers/wdf/specifying-wdf-directives-in-inf-files#umdfdispatcher) · [Microsoft WDF source](https://github.com/microsoft/Windows-Driver-Frameworks/blob/b6191d9543441329154da32f7ab9bdd97228dd3c/src/framework/shared/targets/usb/um/fxusbdeviceum.cpp) · [Memory Integrity validation](https://learn.microsoft.com/en-us/windows-hardware/test/hlk/testref/driver-compatibility-with-device-guard)

An A/B test of the verified release and the local rebuild should capture framework IFR and USB controller traces during the same `MI_01` binding. Capture PnP status and stop at the first failed step. If both builds fail before `GINF`, inspect the first failed USB side-channel or descriptor request before changing layout code. Test an MSVC/WDK build of the kernel candidate separately with Memory Integrity active, so its load result is independent of the USB test. [WDF trace inspection](https://learn.microsoft.com/en-us/windows-hardware/drivers/debuggercmds/-wdfkd-wdflogdump) · [USB event tracing](https://learn.microsoft.com/en-us/windows-hardware/drivers/usbcon/usb-event-tracing-for-windows)

### Working Windows driver on the A1989

The author’s published UMDF DLL was tested with a separate package identity to avoid Driver Store deduplication. The installed DLL matched the published binary byte for byte. WUDF loaded it, but starting `MI_01` still failed with Code 10 and `0xC0000001`. The trace recorded a USB control-transfer failure at that stage.

The working driver is Naozumi520’s `DFRDisplayKm` reference build, driver version `16.31.20.331`. Its SHA-256 is `4B603178AFD08AED907425302002ACA85C07747DB41DB5D40F088749EF3A7340`. The same binary is bundled by MacBook-TouchBar-Windows. On the A1989, the composite parent and `MI_01` started with no reported device errors. T2 Control submitted a frame and opened the digitizer through its normal editor path. The user confirmed the custom layout was visible and the buttons they tried worked. Play/pause, persistence across a restart, and sleep/wake were not tested. [Reference driver release](https://github.com/Naozumi520/DFRDisplayKm/releases/tag/v0.1-alpha-Driver)

The reference driver is test-signed. It was loaded while Windows was already running in Test Mode, with Memory Integrity still enabled. The previously restored boot setting means Test Mode is scheduled to be off at the next restart. Treat the current setup as validated for this Windows session.

## Battery

The **Battery** section shows the current charge and power source, plus the health estimate and cycle count from the Windows battery report. The health estimate divides the full charge capacity by the design capacity. Windows may omit the cycle count. The section updates when the power source changes. It does not change charging settings.

### Firmware charge limit

**Battery → Charge limit** reads the Intel Apple SMC charge ceiling through the signed PawnIO module. It requires the verified Cooling module and administrator access. Read-only hardware testing on the A1989 returned 100%.

The app source bundle includes a source-only patch against [PawnIO.Modules 0.2.12](https://github.com/namazso/PawnIO.Modules/blob/0.2.12/AppleT2Smc.p). The proposed operation checks the existing one-byte BCLM value, accepts a new value from 50 through 100, and returns success only after reading back the requested value. The generic write interface retains the upstream fan-key check. The patch compiled with upstream Pawn compiler 4.1.7152 and the repository CI options. It requires upstream review, signing, and live verification before charge-limit changes can be enabled in the app.

### CPU limits

From **Fans and Power**, set the maximum processor state separately for plugged-in and battery power. Select **Save as…** to keep several AC/battery pairs. Select a saved profile to load its values. **Apply Power Limits** updates the active Windows power plan and reads it back. The redesign removed **Undo last change**; reapply a saved profile instead. Applied settings persist after exit. This limits the Windows processor performance state as a percentage. CPU package watt limits remain pending.

The Windows power profile interop is adapted from [BootCampPerformanceControl at c222861](https://github.com/mksolutionsuniversal/BootCampPerformanceControl/tree/c2228614a1a56a7230d2732d1d14ca5846d3eff7) under the MIT license. The source bundle includes its license.

## Diagnostics

Open **Tools** and select **Scan this PC** to record the model, Windows build, present devices, signed drivers and Windows device-error codes. **Copy report** copies the inventory.

### Trackpad driver preparation

Open **Tools → Trackpad** to see the current A1989 USB trackpad driver and Windows device status. **Back up driver** saves the bound driver package from the Windows driver store. **Save candidate** verifies the checksum of the [Microsoft-signed upstream release](https://github.com/imbushuo/mac-precision-touchpad/releases/tag/2105-3979) and saves its original archive. The candidate INF matches USB VID 05AC, PID 0277, interface 02. The [Wellspring release](https://github.com/Osaul4ik/wellspring-ptp/releases/tag/4012) omits that ID. **Windows settings** opens the existing Windows touchpad controls.

The A1989 currently uses Apple 6.1.8000.6 (oem64.inf). The app tested package backup and candidate preparation while leaving that binding active. Candidate installation, rollback, automatic loading after reboot, and trackpad behavior require hardware validation.

### Audio

Open **Tools → Audio** to see the built-in Apple speaker endpoint, Windows mix format, current volume or mute state, and default input and output. **Test left** and **Test right** play a quiet, 450 ms tone through the selected stereo channel of the Apple speakers using Windows shared-mode audio. The tests use [NAudio Core and WASAPI 2.2.1](https://github.com/naudio/NAudio/tree/v2.2.1), included under the MIT license.

On the A1989, Windows reported stereo 48 kHz and completed both channel playback requests. Acoustic separation and output quality require listening measurements. The [T2 Linux audio reference](https://github.com/kekrby/t2-better-audio) uses a different driver and audio stack. Windows-specific speaker tuning and an open-source replacement audio driver remain pending.

### Startup Disk

Open **Tools → Startup Disk**. The app checks for APFS and HFS+ GPT partitions and looks for an active UEFI boot option whose macOS loader path and partition GUID match. Inspecting firmware requires administrator access. With a verified entry selected, **Restart in macOS** asks for confirmation, schedules one boot through UEFI BootNext, verifies the write, and requests a Windows restart. If another one-time boot is already scheduled, the app reports the conflict.

The A1989 test found only Windows system, reserved, data, and recovery partitions. Restart remained disabled. Parser checks covered a macOS EFI path, Windows and inactive entries, ambiguous paths, and malformed records. BootNext write and reboot require a dual-boot test system. Permanent startup disk selection and Apple-specific boot entries without an explicit EFI file path remain pending.

## Compatibility

The first hardware test is the 2018 A1989 with Windows 10 as its only OS and Boot Camp drivers installed. Its owner confirmed both fans work in RPMac. T2 Control reads both fans and CPU PECI on this machine, including after reopening. Apple also uses the MacBookPro15,2 identifier on a 2019 model, which remains untested.

## Hardware compatibility

| Feature | A1989 / Windows 10 22H2 (19045.7940) | Windows 11 and other Intel T2 Macs |
| --- | --- | --- |
| Control panel, tray and inventory | Tested before the December 2026 redesign. Redesigned windows verified in `--preview` only | Unverified |
| Power Mode presets, Fan Mode tiles, login start, Touch Bar customizer and extra actions | Implemented. Hardware validation pending | Unverified |
| Fan RPM | Both fans previously read via PawnIO, including after reopening | Unverified |
| CPU temperature | CPU PECI (TCXC) read alongside both fans, on refresh and after reopening | Unverified |
| Fan control | Timed boost, early cancel and automatic restoration after forced control panel exit verified. Custom curves implemented. Sleep/wake recovery and the live 95 °C cutoff remain unverified | Unverified |
| Touch Bar | Apple HID detected. Layout preview and binding persistence tested. Physical display and input pending | Unverified |
| Battery health | Live charge, design capacity and full charge capacity tested. Cycle count unavailable | Unverified |
| Windows maximum processor state | AC/DC profile save, reload, apply and undo verified on a temporary plan | Unverified |
| Battery charge limit | SMC ceiling read verified. Write support needs upstream signing and hardware validation | Unverified |
| CPU package watt limits | Pending | Pending |
| Precision Touchpad | Existing driver, original package backup and signed candidate matched by hardware ID. Binding and behavior pending | Unverified |
| Keyboard, Force Touch, haptics and tuning | Pending | Pending |
| Audio and speaker protection | Apple stereo endpoint and both shared-mode channel tests verified. Acoustic tuning and open-source driver pending | Unverified |
| Startup Disk and Restart in macOS | Windows-only detection verified. UEFI parser checked. BootNext and restart require a dual-boot test | Unverified |
| Experimental Touch ID and Windows Hello | Pending | Pending |
| Driver management | PawnIO dependency setup only. Update, removal and rollback pending | Pending |
| Sleep, wake, shutdown and restart | Validation pending | Validation pending |

## Testing

Use [TESTING.md](TESTING.md) after each significant change. It covers display scaling, power modes, fan control including sleep and forced exit, the Touch Bar, battery, login start and Tools.

## Build

Run **Build.cmd** from Windows Terminal or File Explorer. It uses the inbox 64-bit .NET Framework C# compiler and the .NET Standard 2.0 facade installed with .NET Framework 4.8 and writes the executable beside the source folder.

