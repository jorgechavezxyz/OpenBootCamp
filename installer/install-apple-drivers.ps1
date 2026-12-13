# Installs only the Apple Boot Camp drivers this Mac is missing, the way Brigadier finds them:
#   Apple software update catalog -> Boot Camp ESD whose English distribution lists this model
#   (newest PostDate wins) -> BootCampESD.pkg -> Payload -> Payload~ -> WindowsSupport.dmg.
# Unlike Brigadier it verifies the package against the catalog's size and SHA-1 digest, never
# installs the Boot Camp app, and only installs drivers whose INF names a device that has no
# working driver. Drivers are downloaded from Apple at install time (they can't be redistributed).
# Windows still checks every driver's signature when pnputil installs it.
param(
    [string] $Model,              # default: this Mac's model identifier (e.g. MacBookPro15,2)
    [string] $SevenZip,           # path to 7z.exe
    [string] $Work = (Join-Path $env:TEMP 'openbootcamp-drivers'),
    [string] $Source,             # an already-extracted Boot Camp folder (offline / no Wi-Fi)
    [switch] $All,                # also update devices that work with a generic driver
    [switch] $DryRun,             # download and match, but install nothing
    [switch] $Keep,               # keep the download and extracted files
    [switch] $NoPrecisionTouchpad # skip the precision touchpad driver for pre-2018 Macs
)
$ErrorActionPreference = 'Stop'
$PrecisionUrl = 'https://github.com/imbushuo/mac-precision-touchpad/releases/download/2105-3979/Drivers-amd64-ReleaseMSSigned.zip'
$PrecisionHash = 'CEA0449AA773DBBB70ABDFC787BE99335DABBD2719588CEBBB8806F397B4FAD2'
# T2 Macs: Apple's own Boot Camp driver is already a precision touchpad.
$T2Models = 'MacBookPro15,1 MacBookPro15,2 MacBookPro15,3 MacBookPro15,4 MacBookPro16,1 MacBookPro16,2 MacBookPro16,3 MacBookPro16,4 MacBookAir8,1 MacBookAir8,2 MacBookAir9,1 Macmini8,1 iMac20,1 iMac20,2 iMacPro1,1 MacPro7,1' -split ' '
$Catalog = 'https://swscan.apple.com/content/catalogs/others/index-11-10.15-10.14-10.13-10.12-10.11-10.10-10.9-mountainlion-lion-snowleopard-leopard.merged-1.sucatalog'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$log = Join-Path $env:ProgramData 'openbootcamp\apple-drivers.log'
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
function Write-Step([string] $text) { $line = (Get-Date -Format 'HH:mm:ss') + '  ' + $text; Write-Host $line; Add-Content $log $line }

# Devices that need a driver: present, with a Device Manager problem (no driver, failed start...).
function Get-NeedyDevices {
    Get-CimInstance Win32_PnPEntity | Where-Object {
        $_.Present -ne $false -and $_.HardwareID -and ($All -or $_.ConfigManagerErrorCode -ne 0)
    }
}

function Get-MacModel {
    if ($Model) { return $Model }
    (Get-CimInstance Win32_ComputerSystem).Model
}

function Find-BootCampPackage([string] $model) {
    $web = New-Object Net.WebClient
    $web.Encoding = [Text.Encoding]::UTF8   # not the ANSI code page (breaks on CJK Windows)
    $xml = New-Object Xml.XmlDocument
    $xml.XmlResolver = $null
    $xml.LoadXml($web.DownloadString($Catalog))
    $products = $xml.SelectSingleNode('/plist/dict/key[.="Products"]/following-sibling::dict[1]')
    # Model boundaries so MacBookPro1,1 never matches MacBookPro11,1.
    $pattern = '(?<![A-Za-z0-9])' + [regex]::Escape($model) + '(?![0-9])'
    $best = $null
    $id = $null
    foreach ($node in $products.ChildNodes) {
        if ($node.Name -eq 'key') { $id = $node.InnerText; continue }
        $meta = $node.SelectSingleNode('key[.="ServerMetadataURL"]/following-sibling::string[1]')
        if (-not $meta -or $meta.InnerText -notmatch 'BootCamp') { continue }
        $dist = $node.SelectSingleNode('key[.="Distributions"]/following-sibling::dict[1]/key[.="English"]/following-sibling::string[1]')
        if (-not $dist) { continue }
        if ($web.DownloadString($dist.InnerText) -notmatch $pattern) { continue }
        $date = [datetime]$node.SelectSingleNode('key[.="PostDate"]/following-sibling::date[1]').InnerText
        $pkg = $node.SelectSingleNode('key[.="Packages"]/following-sibling::array[1]/dict[1]')
        $item = [pscustomobject]@{
            Id     = $id
            Date   = $date
            Url    = $pkg.SelectSingleNode('key[.="URL"]/following-sibling::string[1]').InnerText -replace '^http:', 'https:'
            Size   = [long]$pkg.SelectSingleNode('key[.="Size"]/following-sibling::integer[1]').InnerText
            Digest = $pkg.SelectSingleNode('key[.="Digest"]/following-sibling::string[1]')
        }
        if ($item.Digest) { $item.Digest = $item.Digest.InnerText }
        if (-not $best -or $item.Date -gt $best.Date) { $best = $item }
    }
    $best
}

function Get-HexHash([Security.Cryptography.HashAlgorithm] $algorithm, [IO.Stream] $stream, [long] $offset, [long] $length) {
    $stream.Position = $offset
    $buffer = New-Object byte[] 1048576
    while ($length -gt 0) {
        $read = $stream.Read($buffer, 0, [int][Math]::Min($buffer.Length, $length))
        if ($read -le 0) { throw 'The package is truncated.' }
        [void]$algorithm.TransformBlock($buffer, 0, $read, $null, 0)
        $length -= $read
    }
    [void]$algorithm.TransformFinalBlock($buffer, 0, 0)
    -join ($algorithm.Hash | ForEach-Object { $_.ToString('x2') })
}

# The catalog's Digest is the SHA-1 of the package's xar table of contents, and the table of
# contents holds a checksum for every file in the package: verify that whole chain.
function Test-XarPackage([string] $path, [string] $digest) {
    $stream = [IO.File]::OpenRead($path)
    try {
        $header = New-Object byte[] 28
        [void]$stream.Read($header, 0, 28)
        if ([Text.Encoding]::ASCII.GetString($header, 0, 4) -ne 'xar!') { throw 'Not an Apple package.' }
        $headerSize = $header[4] * 256 + $header[5]
        $tocSize = [long]0; for ($i = 8; $i -lt 16; $i++) { $tocSize = $tocSize * 256 + $header[$i] }
        $tocHash = Get-HexHash ([Security.Cryptography.SHA1]::Create()) $stream $headerSize $tocSize
        if ($tocHash -ne $digest.ToLowerInvariant()) { throw "The download doesn't match Apple's catalog." }

        $stream.Position = $headerSize + 2   # skip the zlib header
        $inflate = New-Object IO.Compression.DeflateStream($stream, [IO.Compression.CompressionMode]::Decompress, $true)
        $toc = New-Object Xml.XmlDocument
        $toc.XmlResolver = $null
        $toc.Load((New-Object IO.StreamReader($inflate)))
        $heap = $headerSize + $tocSize
        $files = $toc.SelectNodes('//file[data]')
        if ($files.Count -eq 0) { throw 'The package lists no files.' }
        foreach ($file in $files) {
            $data = $file.SelectSingleNode('data')
            $check = $data.SelectSingleNode('archived-checksum')
            $style = $check.GetAttribute('style')
            $algorithm = if ($style -eq 'sha1') { [Security.Cryptography.SHA1]::Create() } elseif ($style -eq 'md5') { [Security.Cryptography.MD5]::Create() } elseif ($style -eq 'sha256') { [Security.Cryptography.SHA256]::Create() } else { throw "Unknown checksum $style." }
            $actual = Get-HexHash $algorithm $stream ($heap + [long]$data.offset) ([long]$data.length)
            if ($actual -ne $check.InnerText.Trim().ToLowerInvariant()) { throw "$($file.name) in the package is damaged." }
        }
    }
    finally { $stream.Dispose() }
}

# Runs a native tool; its stderr is kept as text, never turned into a terminating error.
function Invoke-Native([string] $exe, [string[]] $arguments) {
    $saved = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $exe @arguments 2>&1 | ForEach-Object { "$_" } }
    finally { $ErrorActionPreference = $saved }
}

function Invoke-SevenZip([string] $command, [string] $archive, [string] $out) {
    Invoke-Native $SevenZip @($command, $archive, "-o$out", '-y') | Out-Null
    if ($LASTEXITCODE -gt 1) { throw "7-Zip could not extract $(Split-Path -Leaf $archive) (code $LASTEXITCODE)." }
}

function Get-BootCampFolder {
    if ($Source) { return $Source }
    $model = Get-MacModel
    Write-Step "Looking up the Boot Camp drivers for $model in Apple's catalog..."
    $package = Find-BootCampPackage $model
    if (-not $package) { throw "Apple's catalog has no Boot Camp drivers for $model." }
    Write-Step ("Boot Camp package {0} ({1:N0} MB, {2:yyyy-MM-dd})" -f $package.Id, ($package.Size / 1MB), $package.Date)

    New-Item -ItemType Directory -Force $Work | Out-Null
    $pkg = Join-Path $Work "$($package.Id).pkg"
    $good = (Test-Path $pkg) -and (Get-Item $pkg).Length -eq $package.Size
    if (-not $good) {
        Write-Step "Downloading from Apple..."
        $web = New-Object Net.WebClient
        $web.DownloadFile($package.Url, $pkg)
    }
    if ((Get-Item $pkg).Length -ne $package.Size) { Remove-Item $pkg; throw 'The download is incomplete.' }
    if (-not $package.Digest) { throw "Apple's catalog lists no checksum for this package, so it can't be verified. Use -Source with drivers you trust." }
    try { Test-XarPackage $pkg $package.Digest }
    catch { Remove-Item $pkg; throw }
    Write-Step 'Package verified against Apple''s catalog.'

    # BootCampESD.pkg (xar) -> Payload (gzip) -> Payload~ (cpio) -> WindowsSupport.dmg
    $unpack = Join-Path $Work 'unpack'
    $landing = Join-Path $Work "BootCamp-$($package.Id)"
    if (-not (Test-Path $landing)) {
        Write-Step 'Extracting...'
        if (Test-Path $unpack) { Remove-Item -Recurse -Force $unpack }
        New-Item -ItemType Directory $unpack | Out-Null
        foreach ($archive in @($pkg, (Join-Path $unpack 'Payload'), (Join-Path $unpack 'Payload~'))) {
            if (Test-Path $archive) { Invoke-SevenZip 'e' $archive $unpack }
        }
        $dmg = Get-ChildItem $unpack -Recurse -Filter 'WindowsSupport.dmg' | Select-Object -First 1
        if (-not $dmg) { throw 'WindowsSupport.dmg was not found in the Boot Camp package.' }
        $partial = "$landing.partial"
        if (Test-Path $partial) { Remove-Item -Recurse -Force $partial }
        Invoke-SevenZip 'x' $dmg.FullName $partial
        Rename-Item $partial (Split-Path -Leaf $landing)   # only a finished extraction is reused
        Remove-Item -Recurse -Force $unpack
    }
    $landing
}

# INF files and the hardware IDs each one supports (from its [Models] sections).
function Get-DriverIndex([string] $folder) {
    foreach ($inf in Get-ChildItem $folder -Recurse -Filter *.inf) {
        $text = (Get-Content $inf.FullName -Raw -ErrorAction SilentlyContinue)
        if (-not $text) { continue }
        # 64-bit Windows only installs INFs with an NTamd64 models section.
        if ([Environment]::Is64BitOperatingSystem -and $text -notmatch '(?i)NTamd64') { continue }
        $ids = [regex]::Matches($text, '(?im)^[^;\r\n=]*=[^,\r\n]*,\s*([^;\r\n]+)') | ForEach-Object {
            $_.Groups[1].Value -split ',' | ForEach-Object { $_.Trim().ToUpperInvariant() } | Where-Object { $_ -match '\\' }
        }
        if ($ids) { [pscustomobject]@{ Path = $inf.FullName; Ids = @($ids | Sort-Object -Unique) } }
    }
}

# Some older Boot Camp packages ship drivers inside installers instead of loose INFs: unpack those too.
function Expand-DriverInstallers([string] $folder) {
    foreach ($file in Get-ChildItem $folder -Recurse -Include *.exe, *.msi | Where-Object { $_.FullName -match '\\Drivers\\' -and $_.FullName -notmatch '\.unpacked\\' }) {
        $out = Join-Path $file.DirectoryName ($file.BaseName + '.unpacked')
        if (-not (Test-Path $out)) { Invoke-Native $SevenZip @('x', $file.FullName, "-o$out", '-y') | Out-Null }
    }
}


# Pre-2018 MacBooks: Apple's Boot Camp trackpad driver is a plain mouse. The open-source
# mac-precision-touchpad driver (Microsoft-signed, pinned by SHA-256) makes it a Windows precision
# touchpad with gestures. Installed only for trackpads its INF lists, never on T2 Macs.
function Install-PrecisionTouchpad([string] $model) {
    if ($NoPrecisionTouchpad -or $T2Models -contains $model -or $Source) { return 0 }
    # Optional extra: a download or install problem is logged, never reported as a failed driver setup.
    try { return (Install-PrecisionTouchpadCore $model) }
    catch { Write-Step "Precision touchpad driver skipped: $($_.Exception.Message)"; return 0 }
}

function Install-PrecisionTouchpadCore([string] $model) {
    $folder = Join-Path $Work 'precision-touchpad'
    New-Item -ItemType Directory -Force $folder | Out-Null
    $zip = Join-Path $folder 'drivers.zip'
    Write-Step 'Checking the trackpad for precision touchpad support...'
    # Official release first, then openbootcamp's mirror; either must match the pinned checksum.
    $ok = $false
    foreach ($url in @($PrecisionUrl, 'https://github.com/jorgechavezxyz/openbootcamp-mirror/releases/download/pinned/Drivers-amd64-ReleaseMSSigned.zip')) {
        try {
            (New-Object Net.WebClient).DownloadFile($url, $zip)
            if ((Get-FileHash $zip -Algorithm SHA256).Hash -eq $PrecisionHash) { $ok = $true; break }
            Write-Step "Checksum mismatch from $url"
        } catch { Write-Step "Download failed from ${url}: $($_.Exception.Message)" }
    }
    if (-not $ok) { throw 'The precision touchpad driver could not be downloaded with its pinned checksum.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $out = Join-Path $folder 'x'
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $out)
    $inf = Get-ChildItem $out -Recurse -Filter AmtPtpDevice.inf | Select-Object -First 1
    $ids = (Get-DriverIndex $inf.DirectoryName | Select-Object -First 1).Ids
    $pads = @(Get-CimInstance Win32_PnPEntity | Where-Object {
        $_.HardwareID -and @($_.HardwareID | Where-Object { $ids -contains $_.ToUpperInvariant() }).Count -gt 0 -and $_.Service -notmatch '^AmtPtp' -and $_.Name -notmatch 'Precision' })   # already a precision touchpad
    if (-not $pads) { Write-Step 'No trackpad that needs the precision touchpad driver.'; return 0 }
    Write-Step "Precision touchpad driver for: $(($pads | ForEach-Object Name) -join ', ')"
    if ($DryRun) { return 0 }
    $output = Invoke-Native pnputil.exe @('/add-driver', $inf.FullName, '/install')
    if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 3010 -and $LASTEXITCODE -ne 259) { Write-Step "  failed ($LASTEXITCODE): $($output | Select-Object -Last 1)"; return 1 }
    Write-Step 'Precision touchpad driver installed.'
    return 0
}

try {
    if (-not $SevenZip -or -not (Test-Path $SevenZip)) { throw '7-Zip (7z.exe) is required.' }
    $model = Get-MacModel
    if ((Get-CimInstance Win32_ComputerSystem).Manufacturer -notmatch 'Apple' -and -not $Model) {
        Write-Step 'Not an Apple computer; nothing to do.'; exit 0
    }
    $needy = @(Get-NeedyDevices)
    if (-not $needy) { Write-Step "All devices on this $model have working drivers."; exit (Install-PrecisionTouchpad $model) }
    Write-Step "Devices without a working driver: $($needy.Count)"
    $needy | ForEach-Object { Write-Step "  - $($_.Name) [code $($_.ConfigManagerErrorCode)]" }

    $folder = (Resolve-Path (Get-BootCampFolder)).ProviderPath
    $index = @(Get-DriverIndex $folder)
    $matched = @{}
    $unmatched = @()
    $tryMatch = {
        foreach ($device in $needy) {
            if ($matched.Values | Where-Object { $_ -contains $device.PNPDeviceID }) { continue }
            # Most specific hardware ID first, as Windows ranks them.
            $hit = $null
            foreach ($hw in $device.HardwareID + @($device.CompatibleID)) {
                if (-not $hw) { continue }
                $hit = $index | Where-Object { $_.Ids -contains $hw.ToUpperInvariant() } | Select-Object -First 1
                if ($hit) { break }
            }
            if ($hit) {
                if (-not $matched[$hit.Path]) { $matched[$hit.Path] = @() }
                $matched[$hit.Path] += $device.PNPDeviceID
            }
        }
    }
    & $tryMatch
    if (@($needy).Count -gt (@($matched.Values | ForEach-Object { $_ }).Count)) {
        Expand-DriverInstallers $folder
        $index = @(Get-DriverIndex $folder)
        & $tryMatch
    }
    $done = @($matched.Values | ForEach-Object { $_ })
    $unmatched = @($needy | Where-Object { $done -notcontains $_.PNPDeviceID })

    $failed = 0
    foreach ($inf in $matched.Keys) {
        Write-Step "Driver: $($inf.Substring($folder.Length).TrimStart('\'))"
        if ($DryRun) { continue }
        $output = Invoke-Native pnputil.exe @('/add-driver', $inf, '/install')
        if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 3010 -and $LASTEXITCODE -ne 259) { $failed++; Write-Step "  failed ($LASTEXITCODE): $($output | Select-Object -Last 1)" }
    }
    foreach ($device in $unmatched) { Write-Step "No Apple driver for: $($device.Name)" }
    Write-Step ("{2} {0} driver(s){1}." -f ($matched.Count - $failed), $(if ($failed) { ", $failed failed" } else { '' }), $(if ($DryRun) { 'Would install' } else { 'Installed' }))
    $failed += Install-PrecisionTouchpad $model
    if (-not $Keep -and -not $Source -and -not $DryRun) { Remove-Item -Recurse -Force $Work -ErrorAction SilentlyContinue }
    exit $(if ($failed) { 1 } else { 0 })
}
catch {
    Write-Step "Error: $($_.Exception.Message)"
    exit 2
}
