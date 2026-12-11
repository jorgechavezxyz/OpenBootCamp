# Runs the official Macs Fan Control setup as SYSTEM, so the app its setup launches (/init and
# the final "launch") starts in session 0, never on the user's desktop, then closes it.
# openbootcamp only needs the signed SMC driver (applesmc.sys, service "AppleSMC") it installs.
param([Parameter(Mandatory)] [string] $Setup)
$ErrorActionPreference = 'Stop'
$name = 'openbootcamp-macsfancontrol-setup'
$arguments = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /TASKS=""'
try {
    $action = New-ScheduledTaskAction -Execute $Setup -Argument $arguments
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 10)
    Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings -Force | Out-Null
    Start-ScheduledTask -TaskName $name
    $deadline = (Get-Date).AddMinutes(5)
    Start-Sleep -Seconds 2
    while ((Get-ScheduledTask -TaskName $name).State -eq 'Running' -and (Get-Date) -lt $deadline) {
        # The setup's final step starts the app and returns; close it as soon as it appears.
        Get-Process MacsFanControl -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 300
    }
    $result = (Get-ScheduledTaskInfo -TaskName $name).LastTaskResult
    for ($i = 0; $i -lt 20; $i++) {
        Get-Process MacsFanControl -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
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
