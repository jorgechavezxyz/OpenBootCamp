; openbootcamp installer (Inno Setup 6.7+). Build: ISCC.exe openbootcamp.iss
; Output: outputs\dist\openbootcamp-setup-<version>.exe

#define AppName "openbootcamp"
#define AppVersion "0.5.7"
#define AppExe "openbootcamp.exe"
#define Root ".."
#define Out "..\.."

; Macs Fan Control 1.5.16 (official CrystalIdea release on GitHub): the last Windows version whose
; fan control is free without a 14-day trial.; Macs Fan Control (official CrystalIdea release on GitHub). Its signed SMC driver is what lets
; openbootcamp write the battery charge limit. Pinned by SHA-256: a changed file is never run.
#define MfcUrl "https://github.com/crystalidea/macs-fan-control/releases/download/v1.5.16/macsfancontrol_setup.exe"
#define MfcHash "a87e90fb6bee36be1a8076f79b9a90c79ad386680b26485eb04705e09bb8439c"
; PawnIO (official signed driver) for fans and CPU power limits.
#define PawnUrl "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"
#define PawnHash "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032"

[Setup]
AppId={{6F1B4E2A-0B5C-4D8E-9A7F-2C3D4E5F6A7B}
AppName={#AppName}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=openbootcamp
AppPublisherURL=https://github.com/
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#Out}\dist
OutputBaseFilename=openbootcamp-setup-{#AppVersion}
SetupIconFile={#Root}\branding\openbootcamp.ico
UninstallDisplayIcon={app}\{#AppExe}
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
LicenseFile={#Root}\LICENSE.txt

[Files]
Source: "{#Out}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Out}\IntelMSR.bin"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Out}\IntelMCHBAR.bin"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Root}\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Root}\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "install-mfc-hidden.ps1"; Flags: dontcopy
Source: "install-apple-drivers.ps1"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "7zip\7z.exe"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "..\drivers\apple-drivers.json"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "7zip\7z.dll"; DestDir: "{app}\tools"; Flags: ignoreversion
Source: "7zip\License.txt"; DestDir: "{app}\tools"; DestName: "7-Zip-License.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"

[Tasks]
Name: "appledrivers"; Description: "Install missing Apple hardware drivers (Wi-Fi, keyboard, trackpad, audio, camera...) from Apple, and a precision touchpad driver on pre-2018 MacBooks"
Name: "touchbar"; Description: "Set up the Touch Bar with Windows' built-in drivers (custom layouts, Fn keys, lock screen)"
Name: "pawnio"; Description: "Install PawnIO (signed driver for fan control and CPU power limits)"
Name: "mfc"; Description: "Install the fan control driver (enables fan control without admin and the battery charge limit)"
Name: "startup"; Description: "Start openbootcamp in the tray when I sign in"

[Registry]
; Written by the [Run] entry below as the user who started setup (HKCU here would be the elevated account).

[Run]
; After an upgrade: restart the ThrottleStop add-on (setup closed it) and repair its sign-in task.
Filename: "{app}\{#AppExe}"; Parameters: "--throttlestop run --quiet"; Check: ThrottleStopAddon; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExe}"; Parameters: "--touch-bar-setup"; StatusMsg: "Setting up the Touch Bar..."; Tasks: touchbar; Flags: runhidden waituntilterminated
; The background service (power limits, charge limit, lock-screen Touch Bar) is always installed.
Filename: "{app}\{#AppExe}"; Parameters: "--touch-bar-service-setup"; StatusMsg: "Installing the openbootcamp service..."; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExe}"; Parameters: "--tray"; Description: "Start openbootcamp"; Flags: nowait postinstall runasoriginaluser

Filename: "{sys}\reg.exe"; Parameters: "add HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v ""{#AppName}"" /t REG_SZ /d ""\""{app}\{#AppExe}\"" --tray"" /f"; Tasks: startup; Flags: runhidden runasoriginaluser waituntilterminated

; Unticking "start at sign-in" on an upgrade removes the earlier entry.
Filename: "{sys}\reg.exe"; Parameters: "delete HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v ""{#AppName}"" /f"; Tasks: not startup; Flags: runhidden runasoriginaluser waituntilterminated

[UninstallDelete]
; Logs, helper output and the Apple driver download cache.
Type: filesandordirs; Name: "{commonappdata}\openbootcamp"

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--touch-bar-restore"; RunOnceId: "RestoreTouchBar"; Flags: waituntilterminated
; If openbootcamp made another system the startup disk, put Windows' setting back before it goes.
Filename: "{app}\{#AppExe}"; Parameters: "--speaker-setup off"; RunOnceId: "RemoveSpeakerTuning"; Flags: waituntilterminated runhidden
Filename: "{app}\{#AppExe}"; Parameters: "--throttlestop remove --quiet"; RunOnceId: "RemoveThrottleStop"; Check: ThrottleStopAddon; Flags: waituntilterminated
Filename: "{app}\{#AppExe}"; Parameters: "--startup-disk-windows --quiet"; RunOnceId: "RestoreStartupDisk"; Check: StartupDiskChanged; Flags: waituntilterminated

[Code]
var
  DownloadPage: TDownloadWizardPage;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), 'Downloading drivers from their official releases...', nil);
end;

function TaskDescriptionNote(): String;
begin
  Result := '';
end;

procedure RunOrWarn(const FileName, Params, What: String; Show: Integer);
var
  Code: Integer;
begin
  if not Exec(FileName, Params, '', Show, ewWaitUntilTerminated, Code) then
    MsgBox(What + ' could not be started: ' + SysErrorMessage(Code), mbError, MB_OK)
  else if (Code <> 0) and (Code <> 3010) then
  begin
    Log(What + ' exited with code ' + IntToStr(Code));
    SuppressibleMsgBox(What + ' did not finish (exit code ' + IntToStr(Code) + '). openbootcamp still installs; run setup again later to retry it.', mbInformation, MB_OK, IDOK);
  end;
end;

procedure KillProcess(const Name: String);
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ' + Name, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// A different Macs Fan Control version would keep its own (possibly trial) app; replace it with 1.5.16.
procedure RemoveOtherMfcVersion;
var
  Key, Version, Uninstaller: String;
  Code: Integer;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Macs Fan Control_is1';
  if RegQueryStringValue(HKLM32, Key, 'DisplayVersion', Version) and (Version <> '1.5.16') and
     RegQueryStringValue(HKLM32, Key, 'UninstallString', Uninstaller) then
  begin
    Log('Removing Macs Fan Control ' + Version);
    // As SYSTEM, like the setup, so nothing it starts appears on the desktop.
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop AppleSMC', '', SW_HIDE, ewWaitUntilTerminated, Code);
    ExtractTemporaryFile('install-mfc-hidden.ps1');
    Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' +
      ExpandConstant('{tmp}\install-mfc-hidden.ps1') + '" -Setup "' + RemoveQuotes(Uninstaller) + '" -Arguments "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART"',
      '', SW_HIDE, ewWaitUntilTerminated, Code);
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop AppleSMC', '', SW_HIDE, ewWaitUntilTerminated, Code);
    DeleteFile(ExpandConstant('{commonpf32}\Macs Fan Control\applesmc.sys'));
  end;
end;

procedure MfcQuiet(Root: Integer; const Key: String);
begin
  RegWriteDWordValue(Root, Key, 'UpdateChecker_Auto', 0);
  RegWriteStringValue(Root, Key, 'UpdateChecker_NextCheck', '2099-12-31T00:00:00');
  RegWriteStringValue(Root, Key, 'UpdateChecker_SkipVersion', '99.99.99');
  RegWriteDWordValue(Root, Key, 'RateOnMacupdateSkip', 1);
  RegWriteDWordValue(Root, Key, 'AppFirstRun', 0);
end;

// Macs Fan Control is installed only for its SMC driver: remove its shortcuts, never let the
// app run (its own fan control would fight openbootcamp's), keep it listed in Settings > Apps.
procedure HideMacsFanControl;
var
  Code: Integer;
begin
  KillProcess('MacsFanControl.exe');
  DelTree(ExpandConstant('{commonprograms}\Macs Fan Control'), True, True, True);
  DelTree(ExpandConstant('{userprograms}\Macs Fan Control'), True, True, True);
  DeleteFile(ExpandConstant('{commondesktop}\MacsFanControl.lnk'));
  DeleteFile(ExpandConstant('{userdesktop}\MacsFanControl.lnk'));
  DeleteFile(ExpandConstant('{sys}\config\systemprofile\Desktop\MacsFanControl.lnk'));
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MacsFanControl');
  RegDeleteValue(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MacsFanControl');
  // If anyone ever opens the app: no automatic update checks, no update or rating prompts,
  // no first-run tour. Set for the installing user and for SYSTEM (its setup ran as SYSTEM).
  MfcQuiet(HKCU, 'Software\CrystalIDEA Software\Macs Fan Control');
  MfcQuiet(HKU, 'S-1-5-18\Software\CrystalIDEA Software\Macs Fan Control');
  // Make sure the driver service exists even if the app's /init step did not register it.
  if not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\AppleSMC') then
    Exec(ExpandConstant('{sys}\sc.exe'), 'create AppleSMC type= kernel start= demand binPath= "' +
      ExpandConstant('{commonpf32}\Macs Fan Control\applesmc.sys') + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
  // The driver service is demand-start; openbootcamp starts it when it needs it.
  Exec(ExpandConstant('{sys}\sc.exe'), 'config AppleSMC start= demand', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// Keep only the signed SMC driver: copy applesmc.sys into openbootcamp's folder, remove the
// Macs Fan Control app (so it can't update or replace the driver), then register the driver
// service again from the copy. The file is Apple's signed driver as installed, unchanged.
function ThrottleStopAddon: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\throttlestop\ThrottleStop.exe'));
end;

function StartupDiskChanged: Boolean;
begin
  Result := RegValueExists(HKLM, 'SOFTWARE\openbootcamp\StartupDisk', 'Saved');
end;

procedure KeepDriverOnly;
var
  Code: Integer;
  Source, Target, Uninstaller, ImagePath: String;
begin
  Source := ExpandConstant('{commonpf32}\Macs Fan Control\applesmc.sys');
  Target := ExpandConstant('{app}\driver\applesmc.sys');
  Uninstaller := ExpandConstant('{commonpf32}\Macs Fan Control\unins000.exe');
  if not FileExists(Source) then begin Log('applesmc.sys not found; keeping Macs Fan Control'); exit; end;
  ForceDirectories(ExtractFileDir(Target));
  // openbootcamp may hold the driver open; deleting the service then only marks it, and the
  // re-create below would fail, losing fan and charge control at the next restart.
  KillProcess('openbootcamp.exe');
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop AppleSMC', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if not CopyFile(Source, Target, False) then begin MsgBox('Could not copy the SMC driver; Macs Fan Control was kept.', mbError, MB_OK); exit; end;
  if FileExists(Uninstaller) then
  begin
    ExtractTemporaryFile('install-mfc-hidden.ps1');
    Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' +
      ExpandConstant('{tmp}\install-mfc-hidden.ps1') + '" -Setup "' + Uninstaller + '" -Arguments "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART"',
      '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop AppleSMC', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\sc.exe'), 'delete AppleSMC', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(1000);
  Exec(ExpandConstant('{sys}\sc.exe'), 'create AppleSMC type= kernel start= demand binPath= "' + Target + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if Code <> 0 then
    Exec(ExpandConstant('{sys}\sc.exe'), 'config AppleSMC binPath= "' + Target + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if (Code <> 0) and not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\AppleSMC') then
  begin
    MsgBox('The fan control driver could not be registered (sc exit ' + IntToStr(Code) + '). Restart Windows and run setup again.', mbError, MB_OK);
    exit;
  end;
  Exec(ExpandConstant('{sys}\sc.exe'), 'start AppleSMC', '', SW_HIDE, ewWaitUntilTerminated, Code);
  // A service only marked for deletion (driver still open) keeps its old path: check it really is ours.
  if not RegQueryStringValue(HKLM, 'SYSTEM\CurrentControlSet\Services\AppleSMC', 'ImagePath', ImagePath) or
     (Pos(Lowercase(ExpandConstant('{app}\driver')), Lowercase(ImagePath)) = 0) then
  begin
    MsgBox('The fan control driver could not be moved into openbootcamp''s folder. Restart Windows and run setup again to keep fan control and the charge limit working.', mbError, MB_OK);
    exit;
  end;
  RegWriteDWordValue(HKLM, 'Software\openbootcamp', 'OwnsSmcDriver', 1);
end;

var
  AppleDriversRestart: Boolean;

function EscapeQuotes(S: String): String;
begin
  StringChangeEx(S, '"', '\"', True);
  Result := S;
end;

// Drivers for T2 Macs come in layers: devices behind the T2 (keyboard, trackpad, audio, camera...)
// only show up once the drivers for the bridge itself are loaded, often only after a restart. The
// script exits 3 when it installed drivers and should look again: a task runs it again at the next
// startup (as SYSTEM, hidden), and it removes that task itself once nothing more is missing.
procedure ScheduleAppleDriverResume;
var
  Code: Integer;
  Cmd: String;
begin
  Cmd := '"' + ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe') + '" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' +
    ExpandConstant('{app}\tools\install-apple-drivers.ps1') + '" -Resume';
  Exec(ExpandConstant('{sys}\schtasks.exe'), '/Create /F /TN "openbootcamp\Apple drivers" /SC ONSTART /DELAY 0000:30 /RU SYSTEM /RL HIGHEST /TR "' +
    EscapeQuotes(Cmd) + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if Code <> 0 then Log('Could not schedule the Apple driver pass after restart (schtasks ' + IntToStr(Code) + ')');
end;

function NeedRestart(): Boolean;
begin
  Result := AppleDriversRestart;
end;

// Brigadier-style: finds this Mac's Boot Camp package in Apple's catalog, verifies it, and installs
// only drivers for devices that have none. Does nothing (and downloads nothing) if all devices work.
procedure InstallAppleDrivers;
var
  Code: Integer;
begin
  WizardForm.StatusLabel.Caption := 'Installing missing Apple drivers (may download about 1 GB from Apple)...';
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' +
    ExpandConstant('{app}\tools\install-apple-drivers.ps1') + '" -SevenZip "' + ExpandConstant('{app}\tools\7z.exe') + '"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
  if Code = 3 then
  begin
    AppleDriversRestart := True;
    ScheduleAppleDriverResume;
  end
  else if Code = 2 then
    SuppressibleMsgBox('Some Apple drivers are missing but could not be installed (for example, no internet connection).' + #13#10#13#10 +
      'Connect with Ethernet or USB tethering, then run setup again. Details: ' + ExpandConstant('{commonappdata}\openbootcamp\apple-drivers.log'), mbInformation, MB_OK, IDOK)
  else if Code = 1 then
    SuppressibleMsgBox('Some Apple drivers failed to install. Details: ' + ExpandConstant('{commonappdata}\openbootcamp\apple-drivers.log'), mbInformation, MB_OK, IDOK);
end;

// An earlier install already kept the driver: no need to fetch and remove Macs Fan Control again.
function HaveOwnDriver: Boolean;
var
  Owns: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'Software\openbootcamp', 'OwnsSmcDriver', Owns) and (Owns = 1)
    and FileExists(ExpandConstant('{app}\driver\applesmc.sys'))
    and RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\AppleSMC');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpReady) and (WizardIsTaskSelected('mfc') or WizardIsTaskSelected('pawnio')) then
  begin
    DownloadPage.Clear;
    if WizardIsTaskSelected('pawnio') then
      DownloadPage.Add('{#PawnUrl}', 'PawnIO_setup.exe', '{#PawnHash}');
    if WizardIsTaskSelected('mfc') and not HaveOwnDriver then
      DownloadPage.Add('{#MfcUrl}', 'macsfancontrol_setup.exe', '{#MfcHash}');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;   // verifies each SHA-256; a mismatch raises and nothing is run
      except
        if DownloadPage.AbortedByUser then
          Result := False
        else
          Result := MsgBox('A driver download failed or did not match its expected checksum:' + #13#10#13#10 +
            GetExceptionMessage + #13#10#13#10 + 'Continue without it?', mbError, MB_YESNO) = IDYES;
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

// "sc stop" returns at once and the service can take several seconds to end (it finishes a
// running Wi-Fi restart first): "net stop" waits, and a service still running is ended.
procedure StopService;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\net.exe'), 'stop T2TouchBar', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /FI "SERVICES eq T2TouchBar"', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep = ssInstall then
    // Stop the old service so openbootcamp.exe can be replaced.
    StopService;
  if CurStep = ssPostInstall then
  begin
    if WizardIsTaskSelected('appledrivers') then
      InstallAppleDrivers;
    if WizardIsTaskSelected('pawnio') and FileExists(ExpandConstant('{tmp}\PawnIO_setup.exe')) then
    begin
      WizardForm.StatusLabel.Caption := 'Installing PawnIO...';
      RunOrWarn(ExpandConstant('{tmp}\PawnIO_setup.exe'), '-install -silent', 'The PawnIO installer', SW_HIDE);
    end;
    if WizardIsTaskSelected('mfc') and FileExists(ExpandConstant('{tmp}\macsfancontrol_setup.exe')) then
    begin
      WizardForm.StatusLabel.Caption := 'Installing the fan control driver...';
      // A loaded driver can't be replaced; stop it first.
      Exec(ExpandConstant('{sys}\sc.exe'), 'stop AppleSMC', '', SW_HIDE, ewWaitUntilTerminated, Code);
      RemoveOtherMfcVersion;
      KillProcess('MacsFanControl.exe');
      // Run its setup as SYSTEM so the app it launches never appears on the user's desktop.
      ExtractTemporaryFile('install-mfc-hidden.ps1');
      RunOrWarn(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
        '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + ExpandConstant('{tmp}\install-mfc-hidden.ps1') +
        '" -Setup "' + ExpandConstant('{tmp}\macsfancontrol_setup.exe') + '"', 'The Macs Fan Control installer', SW_HIDE);
      HideMacsFanControl;
      KeepDriverOnly;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code, I: Integer;
  Uninstaller, ImagePath: String;
  Users: TArrayOfString;
begin
  if CurUninstallStep = usUninstall then
  begin
    // "Start when I sign in" lives in the signing-in user's HKCU, not the elevated uninstaller's.
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#AppName}');
    if RegGetSubkeyNames(HKU, '', Users) then
      for I := 0 to GetArrayLength(Users) - 1 do
        RegDeleteValue(HKU, Users[I] + '\Software\Microsoft\Windows\CurrentVersion\Run', '{#AppName}');
    StopService;
    Exec(ExpandConstant('{sys}\sc.exe'), 'delete T2TouchBar', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/Delete /F /TN "openbootcamp\Apple drivers"', '', SW_HIDE, ewWaitUntilTerminated, Code);
    // The driver-only setup registered AppleSMC from our folder: remove that service with us.
    // Only if the service still runs our copy: a later Macs Fan Control install owns it again.
    if RegValueExists(HKLM, 'Software\openbootcamp', 'OwnsSmcDriver') and
       RegQueryStringValue(HKLM, 'SYSTEM\CurrentControlSet\Services\AppleSMC', 'ImagePath', ImagePath) and
       (Pos(Lowercase(ExpandConstant('{app}\driver')), Lowercase(ImagePath)) > 0) then
    begin
      Exec(ExpandConstant('{sys}\sc.exe'), 'stop AppleSMC', '', SW_HIDE, ewWaitUntilTerminated, Code);
      Exec(ExpandConstant('{sys}\sc.exe'), 'delete AppleSMC', '', SW_HIDE, ewWaitUntilTerminated, Code);
      RegDeleteKeyIncludingSubkeys(HKLM, 'Software\openbootcamp');
      DelTree(ExpandConstant('{app}\driver'), True, True, True);
    end;
    Uninstaller := ExpandConstant('{commonpf32}\Macs Fan Control\unins000.exe');
    if FileExists(Uninstaller) and (MsgBox('Also remove Macs Fan Control?',
      mbConfirmation, MB_YESNO) = IDYES) then
    begin
      Exec(ExpandConstant('{sys}\sc.exe'), 'stop AppleSMC', '', SW_HIDE, ewWaitUntilTerminated, Code);
      Exec(Uninstaller, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code);
    end;
  end;
end;

