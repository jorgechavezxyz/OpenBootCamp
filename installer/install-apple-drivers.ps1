# Installs only the Apple Boot Camp drivers this Mac is missing, the way Brigadier finds them:
#   Apple software update catalog -> Boot Camp ESD whose English distribution lists this model
#   (newest PostDate wins) -> BootCampESD.pkg -> Payload -> Payload~ -> WindowsSupport.dmg.
# Unlike Brigadier it verifies the package against the catalog's size and SHA-1 digest, never
# installs the Boot Camp app, and only installs drivers whose INF names a device that has no
# working driver. Drivers are downloaded from Apple at install time (they can't be redistributed).
# Windows still checks every driver's signature when pnputil installs it.
param(
    [string] $Model,              # default: this Mac's model identifier (e.g. MacBookPro15,2)
    [string] $SevenZip = (Join-Path $PSScriptRoot '7z.exe'),   # path to 7z.exe
    # Kept across the restart between passes (SYSTEM's TEMP is a different folder from setup's).
    [string] $Work = (Join-Path $env:ProgramData 'openbootcamp\bootcamp-drivers'),
    [switch] $Resume,             # run by the startup task after a restart: another pass, then clean up
    [string] $Source,             # an already-extracted Boot Camp folder (offline / no Wi-Fi)
    [switch] $All,                # also update devices that work with a generic driver
    [string] $Devices,            # only these devices (PNP device IDs separated by |), working or not: the
                                  # Drivers page's "Use Apple's drivers" for ones on a generic or older driver
    [switch] $DryRun,             # download and match, but install nothing
    [switch] $Keep,               # keep the download and extracted files
    [switch] $NoPrecisionTouchpad, # skip the precision touchpad driver for pre-2018 Macs
    [string] $Manifest,           # write the Boot Camp package's driver list (JSON) here; installs nothing
    # Each Mac's Boot Camp driver list (tools\Build-DriverManifests.ps1): tells before the
    # download whether Apple's package has anything for the devices that need a driver.
    [string] $DriverList = (Join-Path $PSScriptRoot 'apple-drivers.json')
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
# The console shows the time; the log, kept across runs and days, the date too.
function Write-Step([string] $text) { $now = Get-Date; Write-Host ($now.ToString('HH:mm:ss') + '  ' + $text); try { Add-Content $log ($now.ToString('yyyy-MM-dd HH:mm:ss') + '  ' + $text) -ErrorAction Stop } catch { } }
if (-not $Manifest) { try { Add-Content $log ("---- " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + "  run as $([Security.Principal.WindowsIdentity]::GetCurrent().Name): " + (($PSBoundParameters.Keys | ForEach-Object { "-$_" }) -join ' ')) -ErrorAction Stop } catch { } }

# A device's name for the log; some unconfigured devices have none, so their ID stands in.
function Get-DeviceName($device) { if ($device.Name -and $device.Name.Trim()) { $device.Name } else { $device.PNPDeviceID } }

# Devices that need a driver: present, with a Device Manager problem (no driver, failed start...).
function Get-NeedyDevices {
    if ($Devices) {
        $wanted = @($Devices -split '\|' | ForEach-Object { $_.Trim().ToUpperInvariant() } | Where-Object { $_ })
        return Get-CimInstance Win32_PnPEntity | Where-Object { $_.Present -ne $false -and $_.HardwareID -and $wanted -contains $_.PNPDeviceID.ToUpperInvariant() }
    }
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

# Apple Root CA (SHA-1 thumbprint): Boot Camp packages are signed by Apple's "Software Update"
# certificate, issued under it.
$AppleRootCA = '611E5B662C593A08FF58D14AE22452D198DF6C60'

# The table of contents' SHA-1 must be the one Apple signed: the RSA signature in the heap, made
# with the package's own "Software Update" certificate, which must chain to Apple Root CA (pinned,
# so Windows' root store doesn't matter; expired certificates still count, the packages are old).
function Test-XarSignature($toc, [IO.Stream] $stream, [long] $heap, [string] $tocHash) {
    $check = $toc.SelectSingleNode('/xar/toc/checksum')
    $signature = $toc.SelectSingleNode('/xar/toc/signature[@style="RSA"]')
    if (-not $check -or -not $signature) { throw 'The package is not signed.' }
    $read = { param($offset, $size) $buffer = New-Object byte[] $size; $stream.Position = $heap + $offset; if ($stream.Read($buffer, 0, $size) -ne $size) { throw 'The package is truncated.' }; , $buffer }
    $digest = [byte[]] -split ($tocHash -replace '..', '0x$& ')
    $stored = & $read ([long]$check.offset) ([int]$check.size)
    if ([Convert]::ToBase64String($stored) -ne [Convert]::ToBase64String($digest)) { throw 'The package''s table of contents is damaged.' }
    $certs = @($signature.SelectNodes('.//*[local-name()="X509Certificate"]') | ForEach-Object {
        New-Object Security.Cryptography.X509Certificates.X509Certificate2(, [Convert]::FromBase64String(($_.InnerText -replace '\s', '')))
    })
    if (-not $certs) { throw 'The package has no signing certificate.' }
    $leaf = $certs[0]
    if ($leaf.GetNameInfo('SimpleName', $false) -ne 'Software Update' -or $leaf.Subject -notmatch 'O=Apple Inc\.') { throw "The package is signed by $($leaf.Subject), not Apple Software Update." }
    $chain = New-Object Security.Cryptography.X509Certificates.X509Chain
    $chain.ChainPolicy.RevocationMode = 'NoCheck'
    $chain.ChainPolicy.VerificationFlags = 'AllowUnknownCertificateAuthority, IgnoreNotTimeValid'
    foreach ($c in $certs | Select-Object -Skip 1) { [void]$chain.ChainPolicy.ExtraStore.Add($c) }
    $built = $chain.Build($leaf)
    $root = $chain.ChainElements[$chain.ChainElements.Count - 1].Certificate
    $problems = @($chain.ChainStatus | Where-Object { $_.Status -notin 'NoError', 'UntrustedRoot', 'NotTimeValid' })
    if (-not $built -or $problems -or $root.Thumbprint -ne $AppleRootCA) { throw 'The package''s signature does not lead to Apple Root CA.' }
    $sig = & $read ([long]$signature.offset) ([int]$signature.size)
    if (-not $leaf.PublicKey.Key.VerifyHash($digest, '1.3.14.3.2.26', $sig)) { throw 'The package''s signature is not valid.' }
}

# The catalog's Digest is the SHA-1 of the package's xar table of contents (older packages have
# none: then Apple's signature on it is checked instead), and the table of contents holds a
# checksum for every file in the package: verify that whole chain.
function Test-XarPackage([string] $path, [string] $digest) {
    $stream = [IO.File]::OpenRead($path)
    try {
        $header = New-Object byte[] 28
        [void]$stream.Read($header, 0, 28)
        if ([Text.Encoding]::ASCII.GetString($header, 0, 4) -ne 'xar!') { throw 'Not an Apple package.' }
        $headerSize = $header[4] * 256 + $header[5]
        $tocSize = [long]0; for ($i = 8; $i -lt 16; $i++) { $tocSize = $tocSize * 256 + $header[$i] }
        $tocHash = Get-HexHash ([Security.Cryptography.SHA1]::Create()) $stream $headerSize $tocSize
        if ($digest -and $tocHash -ne $digest.ToLowerInvariant()) { throw "The download doesn't match Apple's catalog." }

        $stream.Position = $headerSize + 2   # skip the zlib header
        $inflate = New-Object IO.Compression.DeflateStream($stream, [IO.Compression.CompressionMode]::Decompress, $true)
        $toc = New-Object Xml.XmlDocument
        $toc.XmlResolver = $null
        $toc.Load((New-Object IO.StreamReader($inflate)))
        $heap = $headerSize + $tocSize
        if (-not $digest) { Test-XarSignature $toc $stream $heap $tocHash }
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
    $script:Package = $package

    New-Item -ItemType Directory -Force $Work | Out-Null
    $pkg = Join-Path $Work "$($package.Id).pkg"
    $good = (Test-Path $pkg) -and (Get-Item $pkg).Length -eq $package.Size
    if (-not $good) {
        Write-Step "Downloading from Apple..."
        $web = New-Object Net.WebClient
        $web.DownloadFile($package.Url, $pkg)
    }
    if ((Get-Item $pkg).Length -ne $package.Size) { Remove-Item $pkg; throw 'The download is incomplete.' }
    try { Test-XarPackage $pkg $package.Digest }
    catch { Remove-Item $pkg; throw }
    Write-Step $(if ($package.Digest) { 'Package verified against Apple''s catalog.' } else { 'Package verified by Apple''s signature (the catalog lists no checksum for it).' })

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

# Hardware ID -> the drivers (INF paths, or folder\inf names from the driver list) that list it.
function New-DriverLookup($drivers) {
    $lookup = @{}
    foreach ($d in $drivers) {
        foreach ($id in $d.Ids) {
            $key = $id.ToUpperInvariant()
            if (-not $lookup.ContainsKey($key)) { $lookup[$key] = New-Object Collections.Generic.List[string] }
            if (-not $lookup[$key].Contains($d.Key)) { $lookup[$key].Add($d.Key) }
        }
    }
    $lookup
}

# Every driver in the package that could drive this device. Several INFs often list the same ID
# (Intel's real ME driver and Apple's null driver, two Broadcom Bluetooth drivers...): all of them
# are offered and Windows keeps the best-ranked (signature, ID match, date, version), as Apple's
# own Boot Camp setup does. A hardware ID match always outranks a compatible ID one, so compatible
# IDs only count when no driver lists any of the hardware IDs.
function Find-DriverCandidates($lookup, $device) {
    foreach ($tier in @(, @($device.HardwareID)) + @(, @($device.CompatibleID))) {
        $hits = @()
        foreach ($id in $tier) {
            if (-not $id) { continue }
            $list = $lookup[$id.ToUpperInvariant()]
            if ($list) { $hits += @($list) }
        }
        if ($hits) { return @($hits | Sort-Object -Unique) }
    }
    @()
}

# The built-in driver list's entry for this model, or $null (no list, or a model it doesn't cover).
function Get-ListedPackage([string] $model) {
    if (-not $DriverList -or -not (Test-Path -LiteralPath $DriverList)) { return $null }
    try {
        $data = [IO.File]::ReadAllText($DriverList) | ConvertFrom-Json
        $id = $data.models.$model
        if (-not $id) { return $null }
        $package = $data.packages.$id
        [pscustomobject]@{
            Id      = $id
            Drivers = @($package.drivers | ForEach-Object { [pscustomobject]@{ Key = "$($_.folder)\$($_.inf)"; Ids = @($_.ids) } })
        }
    } catch { Write-Step "Driver list unreadable, checking the package itself: $($_.Exception.Message)"; $null }
}

# Ends a run that installed $installed driver(s) with $failed failures: Windows Update for what
# Apple has no driver for, the precision touchpad driver, then the exit code.
function Complete-Run([int] $installed, [int] $failed, $unmatched) {
    foreach ($device in $unmatched) { Write-Step "No Apple driver for: $(Get-DeviceName $device)" }
    # Many devices on T2 Macs (and the Wi-Fi card) get their drivers from Windows Update, not Boot
    # Camp. A fresh Windows only fetches those later on its own: ask for them now.
    # Not for chosen devices: they work already, and Windows Update brings its own drivers on its own.
    if ($unmatched -and -not $All -and -not $Devices) { $wu = Install-WindowsUpdateDrivers; if ($wu -gt 0) { $installed++ } }
    $failed += Install-PrecisionTouchpad $model
    if ($failed) { Exit-Pass 1 }
    # Something was installed: devices behind it may appear after a restart.
    Exit-Pass $(if ($installed -gt 0) { 3 } else { 0 })
}

# For the app's Drivers page: every driver in the package with its class, version and the hardware
# IDs it supports, so installed drivers can be compared without downloading the package again.
function Write-DriverManifest([string] $folder, [string] $path) {
    $drivers = foreach ($inf in Get-ChildItem $folder -Recurse -Filter *.inf | Sort-Object FullName) {
        $text = Get-Content $inf.FullName -Raw -ErrorAction SilentlyContinue
        if (-not $text -or $text -notmatch '(?i)NTamd64') { continue }
        $ids = [regex]::Matches($text, '(?im)^[^;\r\n=]*=[^,\r\n]*,\s*([^;\r\n]+)') | ForEach-Object {
            $_.Groups[1].Value -split ',' | ForEach-Object { $_.Trim().ToUpperInvariant() } | Where-Object { $_ -match '\\' }
        }
        if (-not $ids) { continue }
        [ordered]@{
            inf     = $inf.Name
            folder  = (Split-Path -Leaf $inf.DirectoryName)
            class   = ([regex]::Match($text, '(?im)^\s*Class\s*=\s*"?([^"\r\n;]+)')).Groups[1].Value.Trim()
            version = ([regex]::Match($text, '(?im)^\s*DriverVer\s*=\s*[^,\r\n]*,\s*([0-9.]+)')).Groups[1].Value
            ids     = @($ids | Sort-Object -Unique)
        }
    }
    $info = [ordered]@{
        model   = (Get-MacModel)
        package = $(if ($script:Package) { $script:Package.Id } else { Split-Path -Leaf $folder })
        date    = $(if ($script:Package) { $script:Package.Date.ToString('yyyy-MM-dd') } else { '' })
        drivers = @($drivers)
    }
    [IO.File]::WriteAllText($path, ($info | ConvertTo-Json -Depth 5 -Compress), (New-Object Text.UTF8Encoding($false)))
    Write-Step "Driver list for $($info.model) ($($info.drivers.Count) drivers) written to $path"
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
    if ($NoPrecisionTouchpad -or $Devices -or $T2Models -contains $model -or $Source) { return 0 }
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

# Driver updates Windows Update offers this PC that aren't installed yet. Returns how many were
# installed. Problems are logged, never fatal: Windows Update will still offer them later.
function Install-WindowsUpdateDrivers {
    try {
        Write-Step 'Asking Windows Update for the remaining drivers...'
        $session = New-Object -ComObject Microsoft.Update.Session
        $session.ClientApplicationID = 'openbootcamp'
        $found = $session.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver' and IsHidden=0").Updates
        if ($found.Count -eq 0) { Write-Step 'Windows Update has no drivers to add.'; return 0 }
        $list = New-Object -ComObject Microsoft.Update.UpdateColl
        foreach ($u in $found) { Write-Step "  - $($u.Title)"; if (-not $u.EulaAccepted) { $u.AcceptEula() }; [void]$list.Add($u) }
        if ($DryRun) { return 0 }
        $download = $session.CreateUpdateDownloader(); $download.Updates = $list; [void]$download.Download()
        $install = $session.CreateUpdateInstaller(); $install.Updates = $list
        $result = $install.Install()
        $ok = 0; for ($i = 0; $i -lt $list.Count; $i++) { if ($result.GetUpdateResult($i).ResultCode -eq 2) { $ok++ } }
        Write-Step "Windows Update installed $ok of $($list.Count) driver(s)."
        return $ok
    } catch { Write-Step "Windows Update drivers skipped: $($_.Exception.Message)"; return 0 }
}

$TaskName = '\openbootcamp\Apple drivers'
$PassFile = Join-Path $env:ProgramData 'openbootcamp\apple-drivers-pass.txt'
$MaxPasses = 3

# Deletes a folder tree as SYSTEM without following links inside it (Windows PowerShell's
# Remove-Item -Recurse follows junctions, which would let a planted link point it at other files).
function Remove-Tree([string] $path) {
    if (-not (Test-Path -LiteralPath $path)) { return }
    $item = Get-Item -LiteralPath $path -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { [IO.Directory]::Delete($path, $false); return }
    Invoke-Native "$env:WINDIR\System32\cmd.exe" @('/d', '/c', 'rmdir', '/s', '/q', $path) | Out-Null
    if (Test-Path -LiteralPath $path) { throw "Could not remove $path" }
}

# Ends the run. 3 = drivers were installed and new devices may appear after a restart: keep the
# download for the next pass. Anything else (or the last allowed pass) is final: clean up.
function Exit-Pass([int] $code) {
    $pass = 1; try { $pass = [int](Get-Content $PassFile -ErrorAction Stop) + 1 } catch { }
    if ($code -eq 3 -and $pass -ge $MaxPasses) { Write-Step "Stopping after $pass passes."; $code = 0 }
    if ($code -eq 3 -and -not $DryRun) {
        Set-Content $PassFile $pass
        Write-Step 'Restart Windows to finish: more Apple devices can appear once these drivers load.'
    } else {
        Remove-Item $PassFile -ErrorAction SilentlyContinue
        if ($Resume) { Invoke-Native schtasks.exe @('/Delete', '/F', '/TN', $TaskName) | Out-Null }
        if (-not $Keep -and -not $Source -and -not $DryRun) { try { Remove-Tree $Work } catch { } }
    }
    exit $code
}

# The download folder is in ProgramData, where users can create files, and the startup pass
# installs drivers from it as SYSTEM: only Administrators and SYSTEM may write there. A folder
# that existed before this run (not left by an earlier pass of ours) is not trusted: start over.
function Protect-WorkFolder {
    if ($Source -or $DryRun -or $Manifest) { return }
    # Ours only if Administrators or SYSTEM own it, nobody else may write to it, and an earlier
    # pass left its counter.
    if (Test-Path $Work) {
        $trusted = $false
        try {
            $acl = Get-Acl $Work
            $owner = (New-Object Security.Principal.NTAccount($acl.Owner)).Translate([Security.Principal.SecurityIdentifier]).Value
            $others = @($acl.Access | Where-Object {
                $sid = ''; try { $sid = $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value } catch { }
                $sid -notin @('S-1-5-18', 'S-1-5-32-544') -and ($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]'Write, Modify, CreateFiles, AppendData')
            })
            $trusted = $owner -in @('S-1-5-18', 'S-1-5-32-544') -and $others.Count -eq 0 -and (Test-Path $PassFile)
        } catch { }
        if (-not $trusted) { Remove-Tree $Work }
    }
    if (-not (Test-Path $Work)) {
        New-Item -ItemType Directory $Work | Out-Null
        Invoke-Native icacls.exe @($Work, '/setowner', '*S-1-5-32-544') | Out-Null
        Invoke-Native icacls.exe @($Work, '/inheritance:r', '/grant:r', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F') | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not protect the driver download folder.' }
    }
}

try {
    if ((Get-Item -LiteralPath (Split-Path $Work) -Force -ErrorAction SilentlyContinue).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "$(Split-Path $Work) is a link." }
    Protect-WorkFolder
    if ($Resume) {
        Write-Step 'Continuing Apple driver setup after restart...'
        # Early in startup: give the network up to two minutes (only needed if the download is gone).
        for ($i = 0; $i -lt 24 -and -not (Test-Connection swscan.apple.com -Count 1 -Quiet -ErrorAction SilentlyContinue); $i++) { Start-Sleep 5 }
    }
    if (-not $SevenZip -or -not (Test-Path $SevenZip)) { throw '7-Zip (7z.exe) is required.' }
    if ($Manifest) {
        $folder = (Resolve-Path (Get-BootCampFolder)).ProviderPath
        Expand-DriverInstallers $folder
        Write-DriverManifest $folder $Manifest
        exit 0
    }
    $model = Get-MacModel
    if ((Get-CimInstance Win32_ComputerSystem).Manufacturer -notmatch 'Apple' -and -not $Model) {
        Write-Step 'Not an Apple computer; nothing to do.'; Exit-Pass 0
    }
    $needy = @(Get-NeedyDevices)
    if (-not $needy -and $Devices) { Write-Step 'The chosen devices are no longer connected.'; Exit-Pass 0 }
    if (-not $needy) { Write-Step "All devices on this $model have working drivers."; Exit-Pass (Install-PrecisionTouchpad $model) }
    Write-Step "$(if ($Devices) { 'Devices to move to Apple''s driver' } else { 'Devices without a working driver' }): $($needy.Count)"
    $needy | ForEach-Object { Write-Step "  - $(Get-DeviceName $_) [code $($_.ConfigManagerErrorCode)]" }

    # Without a download: if the built-in list says Apple's package has nothing for these devices,
    # skip its 0.5-1.8 GB download and go straight to Windows Update.
    if (-not $Source) {
        $listed = Get-ListedPackage $model
        if ($listed) {
            $lookup = New-DriverLookup $listed.Drivers
            $fixable = @($needy | Where-Object { @(Find-DriverCandidates $lookup $_).Count -gt 0 })
            if (-not $fixable) {
                Write-Step "Boot Camp package $($listed.Id) has no driver for these devices: not downloading it."
                Complete-Run 0 0 $needy
            }
            foreach ($device in $fixable) { Write-Step "Apple's package has: $(Get-DeviceName $device) -> $((Find-DriverCandidates $lookup $device) -join ', ')" }
        }
    }

    $folder = (Resolve-Path (Get-BootCampFolder)).ProviderPath
    $matched = @{}       # INF path -> devices it may drive
    $done = @{}          # device -> its candidate INFs
    $tryMatch = {
        $lookup = New-DriverLookup @(Get-DriverIndex $folder | ForEach-Object { [pscustomobject]@{ Key = $_.Path; Ids = $_.Ids } })
        foreach ($device in $needy) {
            if ($done.ContainsKey($device.PNPDeviceID)) { continue }
            $hits = @(Find-DriverCandidates $lookup $device)
            if (-not $hits) { continue }
            $done[$device.PNPDeviceID] = $hits
            foreach ($inf in $hits) {
                if (-not $matched[$inf]) { $matched[$inf] = @() }
                $matched[$inf] += $device.PNPDeviceID
            }
            if ($hits.Count -gt 1) { Write-Step "$(Get-DeviceName $device): $($hits.Count) Apple drivers fit, Windows keeps the best" }
        }
    }
    & $tryMatch
    if ($done.Count -lt $needy.Count) {
        Expand-DriverInstallers $folder
        & $tryMatch
    }
    $unmatched = @($needy | Where-Object { -not $done.ContainsKey($_.PNPDeviceID) })

    # pnputil /install only replaces a device's driver when the new one ranks better, so offering
    # every candidate leaves each device on the best of them whatever the order.
    # 259: added to the driver store, but a better-ranked driver already runs the device: not a change.
    $failed = 0; $changed = 0
    foreach ($inf in $matched.Keys | Sort-Object) {
        # Folder\file.inf: the Boot Camp folder's path can be spelled differently (8.3 names) from the INF's.
        Write-Step "Driver: $(Split-Path -Leaf (Split-Path -Parent $inf))\$(Split-Path -Leaf $inf)"
        if ($DryRun) { continue }
        $output = Invoke-Native pnputil.exe @('/add-driver', $inf, '/install')
        if ($LASTEXITCODE -eq 0 -or $LASTEXITCODE -eq 3010) { $changed++ }
        elseif ($LASTEXITCODE -eq 259) { Write-Step '  kept the driver already in use (it ranks better)' }
        else { $failed++; Write-Step "  failed ($LASTEXITCODE): $($output | Select-Object -Last 1)" }
    }
    if ($DryRun) { $changed = $matched.Count; Write-Step "Would offer $($matched.Count) driver(s)." }
    else { Write-Step ("Installed {0} driver(s){1}." -f $changed, $(if ($failed) { ", $failed failed" } else { '' })) }
    Complete-Run $changed $failed $unmatched
}
catch {
    Write-Step "Error: $($_.Exception.Message)"
    Exit-Pass 2
}
