# Builds drivers\apple-drivers.json, the list of drivers in Apple's Boot Camp package for each Mac
# model, which the app's Drivers page compares with what is installed. For each model it finds the
# package in Apple's catalog, downloads and verifies it (once per package: several models share
# one), and records every driver's class, version and hardware IDs. Needs no admin rights.
#
#   tools\Build-DriverManifests.ps1 -Models MacBookPro15,2 -SevenZip C:\path\to\7z.exe
#   tools\Build-DriverManifests.ps1 -SevenZip ...            (every model the app knows, ~0.5-1 GB per package)
#
# Models already in the file are kept; -Refresh builds them again.
param(
    [string[]] $Models,
    [Parameter(Mandatory)] [string] $SevenZip,
    [string] $Cache = (Join-Path $env:TEMP 'openbootcamp-bootcamp-cache'),   # downloads, kept for reruns
    [string] $Out = (Join-Path $PSScriptRoot '..\drivers\apple-drivers.json'),
    [switch] $Refresh,
    [switch] $KeepDownloads   # keep every package in the cache (by default only the latest, to save disk)
)
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot '..\installer\install-apple-drivers.ps1'
if (-not $Models) {
    # Every model in the app's table (src\MacModels.cs).
    $source = Get-Content (Join-Path $PSScriptRoot '..\src\MacModels.cs') -Raw
    $Models = [regex]::Matches($source, 'Add\("([A-Za-z]+[0-9]+,[0-9]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
}

$data = [ordered]@{ format = 1; models = [ordered]@{}; packages = [ordered]@{} }
if (Test-Path $Out) {
    $old = Get-Content $Out -Raw | ConvertFrom-Json
    foreach ($p in $old.models.PSObject.Properties) { $data.models[$p.Name] = $p.Value }
    foreach ($p in $old.packages.PSObject.Properties) { $data.packages[$p.Name] = $p.Value }
}

New-Item -ItemType Directory -Force $Cache | Out-Null
foreach ($model in $Models) {
    if ($data.models.Contains($model) -and -not $Refresh) { Write-Host "$model`: already listed"; continue }
    Write-Host "=== $model"
    $tmp = Join-Path $Cache "$model.json"
    Remove-Item $tmp -ErrorAction SilentlyContinue
    # Apple's catalog sometimes fails a request: one retry before giving up on a model.
    for ($try = 1; $try -le 2 -and -not (Test-Path $tmp); $try++) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $script -Model $model -SevenZip $SevenZip -Work $Cache -Keep -Manifest $tmp
        if ($LASTEXITCODE -ne 0 -and $try -eq 1) { Write-Host "$model`: retrying (exit $LASTEXITCODE)"; Start-Sleep 10 }
    }
    if (-not (Test-Path $tmp)) { Write-Warning "$model`: no Boot Camp package"; continue }
    $m = Get-Content $tmp -Raw | ConvertFrom-Json
    $data.models[$model] = $m.package
    $data.packages[$m.package] = [ordered]@{ date = $m.date; drivers = $m.drivers }
    # Models are sorted, so ones sharing a package come together: keep only the current package.
    if (-not $KeepDownloads) {
        foreach ($item in Get-ChildItem $Cache | Where-Object { $_.Name -match '^(BootCamp-)?([0-9]{3}-[0-9]+)' -and $Matches[2] -ne $m.package }) {
            if ($item.PSIsContainer) { cmd /d /c rmdir /s /q "$($item.FullName)" } else { Remove-Item $item.FullName }
        }
    }
}

# Drop packages no model points at any more.
$used = @($data.models.Values)
foreach ($id in @($data.packages.Keys)) { if ($used -notcontains $id) { $data.packages.Remove($id) } }
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
[IO.File]::WriteAllText([IO.Path]::GetFullPath($Out), ($data | ConvertTo-Json -Depth 6 -Compress), (New-Object Text.UTF8Encoding($false)))
Write-Host ("{0} models, {1} packages, {2:N0} KB -> {3}" -f $data.models.Count, $data.packages.Count, ((Get-Item $Out).Length / 1KB), $Out)
