# Runs the official Macs Fan Control setup as SYSTEM, so the app its setup launches (/init and
# the final "launch") starts in session 0, never on the user's desktop, then closes it.
# openbootcamp only needs the signed SMC driver (applesmc.sys, service "AppleSMC") it installs.
param([Parameter(Mandatory)] [string] $Setup, [string] $Arguments = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /TASKS=""')
$ErrorActionPreference = 'Stop'
$name = 'openbootcamp-macsfancontrol-setup'
try {
    $action = New-ScheduledTaskAction -Execute $Setup -Argument $Arguments
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 10)
    Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings -Force | Out-Null
    Start-ScheduledTask -TaskName $name
    $deadline = (Get-Date).AddMinutes(10)   # the same as the task's own time limit
    Start-Sleep -Seconds 2
    while ((Get-ScheduledTask -TaskName $name).State -eq 'Running' -and (Get-Date) -lt $deadline) {
        # Let "MacsFanControl.exe /init" (registers the SMC driver) finish; it runs in session 0.
        Start-Sleep -Milliseconds 300
    }
    if ((Get-ScheduledTask -TaskName $name).State -eq 'Running') {
        # Still running at the limit: stop it rather than leave it running beside the installer.
        Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
        $result = 1460   # ERROR_TIMEOUT
    }
    else { $result = (Get-ScheduledTaskInfo -TaskName $name).LastTaskResult }
    for ($i = 0; $i -lt 20; $i++) {
        # Only the copy this setup started (session 0); a Macs Fan Control the user runs is left alone.
        Get-Process MacsFanControl -ErrorAction SilentlyContinue | Where-Object SessionId -eq 0 | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 250
    }
    # Never start the app at sign-in, for any account.
    foreach ($key in 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run',
                     'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run',
                     'Registry::HKEY_USERS\S-1-5-18\Software\Microsoft\Windows\CurrentVersion\Run') {
        Remove-ItemProperty -Path $key -Name 'MacsFanControl' -ErrorAction SilentlyContinue
    }
    exit $result
}
finally {
    Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
}
