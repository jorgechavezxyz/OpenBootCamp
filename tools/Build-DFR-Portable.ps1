[CmdletBinding()]
param(
    [ValidateSet('x64', 'ARM64')][string]$Architecture = 'x64',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$KitRoot = "${env:ProgramFiles(x86)}\Windows Kits\10",
    [string]$KitVersion,
    [string]$CrtIncludePath,
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'

function Invoke-Checked([string]$Executable, [string[]]$Arguments) {
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Executable failed with exit code $LASTEXITCODE"
    }
}

$repoRoot = Split-Path $PSScriptRoot -Parent
$sourceRoot = Join-Path $repoRoot 'src\DFRDisplayKm'
if (!$KitVersion) {
    $KitVersion = (Get-ChildItem (Join-Path $KitRoot 'Include') -Directory |
        Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).Name
}
if (!$KitVersion) { throw 'A Windows SDK and WDK are required.' }
$clang = (Get-Command clang-cl.exe -ErrorAction Stop).Source
$llvmBin = Split-Path $clang -Parent
$linker = Join-Path $llvmBin 'lld-link.exe'
$dlltool = Join-Path $llvmBin 'llvm-dlltool.exe'
if (!$CrtIncludePath) {
    $CrtIncludePath = Join-Path (Split-Path $llvmBin -Parent) 'x86_64-w64-mingw32\include'
}
if (!(Test-Path -LiteralPath (Join-Path $CrtIncludePath 'string.h'))) {
    throw 'Pass -CrtIncludePath pointing to MSVC or LLVM-MinGW C runtime headers.'
}
if ($Architecture -eq 'ARM64' -and
    (Test-Path -LiteralPath (Join-Path $CrtIncludePath '_mingw.h'))) {
    throw 'ARM64 requires MSVC CRT headers via -CrtIncludePath; the x64 MinGW headers do not support ARM64 varargs.'
}
$archName = $Architecture.ToLowerInvariant()
$target = if ($Architecture -eq 'ARM64') { 'aarch64-pc-windows-msvc' } else { 'x86_64-pc-windows-msvc' }
$dllMachine = if ($Architecture -eq 'ARM64') { 'arm64' } else { 'i386:x86-64' }
$output = Join-Path $repoRoot "build\DFRDisplayUmdf\$Architecture\$Configuration"
$objects = Join-Path $repoRoot "intermediate\DFRDisplayUmdf\$Architecture\$Configuration"
$kitInclude = Join-Path $KitRoot "Include\$KitVersion"
$kitBin = Join-Path $KitRoot "bin\$KitVersion\x64"
$kitLib = Join-Path $KitRoot "Lib\$KitVersion\um\$archName"
$wdfInclude = Join-Path $KitRoot 'Include\wdf\umdf\2.15'
$wdfStub = Join-Path $KitRoot "Lib\wdf\umdf\$archName\2.15\WdfDriverStubUm.lib"
New-Item -ItemType Directory -Path $output, $objects -Force | Out-Null
$sources = @('DebugUtils', 'Device', 'DfrDisplay', 'DfrProtocol', 'DfrTransport', 'Driver', 'Queue')
# The SDK BuildTools NuGet package lacks the WPP templates. Compile out tracing only.
$tracing = @"
#define TraceEvents(...) ((void)0)
#define WPP_INIT_TRACING(...) ((void)0)
#define WPP_CLEANUP(...) ((void)0)
"@
foreach ($name in 'Device', 'DfrDisplay', 'DfrTransport', 'Driver', 'Queue') {
    Set-Content -LiteralPath (Join-Path $objects "$name.tmh") -Value $tracing -Encoding ascii
}
$compileArgs = @('/nologo', '/c', '/TC', '/W4', '/GS', '/guard:cf',
    "/clang:--target=$target",
    # WDK-generated WPP macros rely on the MSVC legacy preprocessor.
    '/clang:-Wno-invalid-token-paste', '/clang:-Wno-extern-initializer',
    '/clang:-Wno-unknown-pragmas', '/clang:-Wno-unused-local-typedef',
    '/D_WIN32_WINNT=0x0A00', '/DUMDF_VERSION_MAJOR=2', '/DUMDF_VERSION_MINOR=15',
    '/DUMDF_DRIVER', "/I$sourceRoot\include", "/I$objects",
    '/imsvc', $wdfInclude, '/imsvc', "$kitInclude\shared",
    '/imsvc', "$kitInclude\um", '/imsvc', $CrtIncludePath)
if ($Configuration -eq 'Debug') { $compileArgs += '/Od', '/D_DEBUG' }
else { $compileArgs += '/O2' }
$objectFiles = @()
foreach ($name in $sources) {
    $objectFile = Join-Path $objects "$name.obj"
    Invoke-Checked $clang ($compileArgs + "/Fo$objectFile" + (Join-Path $sourceRoot "$name.c"))
    $objectFiles += $objectFile
}
# C-only driver: import the three CRT routines from the Windows system runtime.
# BufferOverflowU supplies Microsoft's DLL startup and /GS cookie initialization.
$crtDefinition = Join-Path $objects 'CrtImports.def'
@"
LIBRARY msvcrt.dll
EXPORTS
    memcpy
    memset
    strlen
"@ | Set-Content -LiteralPath $crtDefinition -Encoding ascii
$crtLibrary = Join-Path $objects 'CrtImports.lib'
Invoke-Checked $dlltool @('-m', $dllMachine, '-d', $crtDefinition, '-l', $crtLibrary)
$resource = Join-Path $objects 'Resource.res'
Invoke-Checked (Join-Path $kitBin 'rc.exe') @('/nologo',
    '/I', "$sourceRoot\include", '/I', "$kitInclude\um", '/I', "$kitInclude\shared",
    '/fo', $resource, (Join-Path $sourceRoot 'Resource.rc'))
$linkArgs = @('/dll', '/entry:_DllMainCRTStartupForGS', '/nodefaultlib',
    '/guard:cf', '/dynamicbase', '/nxcompat', '/subsystem:windows,10.0',
    "/libpath:$kitLib", $wdfStub, 'ntdll.lib', 'kernel32.lib', 'advapi32.lib',
    'BufferOverflowU.lib', $crtLibrary)
$driverDll = Join-Path $output 'DFRDisplayUmdf.dll'
Invoke-Checked $linker ($linkArgs + "/out:$driverDll" + $resource + $objectFiles)
foreach ($inf in @('DFRDisplayUmdf.inf', 'DFRUsbCcgp.inf')) {
    Copy-Item -LiteralPath (Join-Path $sourceRoot $inf) -Destination $output -Force
}
if (!$SkipTests -and $Architecture -eq 'x64') {
    $testDll = Join-Path $objects 'protocol-tests.dll'
    Invoke-Checked $linker ($linkArgs + @("/out:$testDll",
        '/export:DfrFrameRequestSize', '/export:DfrBuildFrameRequest',
        '/export:DfrBuildGenericRequest',
        '/export:DfrValidateInformation', '/export:DfrValidateFrameAcknowledgement',
        (Join-Path $objects 'DfrProtocol.obj')))
    Invoke-Checked (Get-Command python.exe -ErrorAction Stop).Source @(
        (Join-Path $repoRoot 'tests\test_protocol.py'), $testDll)
}
$inf2cat = Join-Path $KitRoot "bin\$KitVersion\x86\Inf2Cat.exe"
$os = if ($Architecture -eq 'ARM64') { '10_ARM64' } else { '10_X64' }
Invoke-Checked $inf2cat @("/driver:$output", "/os:$os", '/uselocaltime')
Write-Output "UMDF driver package: $output"
