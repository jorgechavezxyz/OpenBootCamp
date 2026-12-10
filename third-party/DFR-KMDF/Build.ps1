param(
    [Parameter(Mandatory=$true)][string] $WdkRoot,
    [Parameter(Mandatory=$true)][string] $SdkRoot,
    [Parameter(Mandatory=$true)][string] $LlvmBin,
    [string] $KitVersion = '10.0.26100.0',
    [string] $OutputDirectory = (Join-Path $PSScriptRoot 'build')
)
$ErrorActionPreference='Stop'
$kit=(Resolve-Path -LiteralPath $WdkRoot).Path
$sdk=(Resolve-Path -LiteralPath $SdkRoot).Path
$bin=(Resolve-Path -LiteralPath $LlvmBin).Path
$dst=$PSScriptRoot
$out=$OutputDirectory
New-Item -ItemType Directory -Path $out -Force | Out-Null
$out=(Resolve-Path -LiteralPath $out).Path
$inc=Join-Path $kit ("Include\$KitVersion")
$common=Join-Path $sdk ("Include\$KitVersion")
$wdfInc=Join-Path $kit 'Include\wdf\kmdf\1.15'
$wdfLib=Join-Path $kit 'Lib\wdf\kmdf\x64\1.15'
$lib=Join-Path $kit ("Lib\$KitVersion\km\x64")
$objects=@()
foreach($name in 'Device','Driver','Queue','DfrTransport','DfrProtocol','DfrDisplay','DebugUtils'){
    '#define TraceEvents(...) ((void)0)','#define WPP_INIT_TRACING(...) ((void)0)','#define WPP_CLEANUP(...) ((void)0)' | Set-Content -LiteralPath (Join-Path $out "$name.tmh") -Encoding ascii
    $obj=Join-Path $out "$name.obj"
    & (Join-Path $bin 'clang-cl.exe') /nologo /c /TC /O2 /GS /guard:cf /kernel /Zl /W3 /D_AMD64_ /D_KERNEL_MODE /DNTDDI_VERSION=0x0A000000 /D_WIN32_WINNT=0x0A00 /DKMDF_VERSION_MAJOR=1 /DKMDF_VERSION_MINOR=15 /clang:--target=x86_64-pc-windows-msvc /clang:-Wno-invalid-token-paste "/I$dst\include" "/I$out" /imsvc $wdfInc /imsvc "$inc\km" /imsvc "$common\shared" /imsvc "$inc\km\crt" "/Fo$obj" (Join-Path $dst "$name.c")
    if($LASTEXITCODE){exit $LASTEXITCODE}
    $objects += $obj
}
& (Join-Path $bin 'lld-link.exe') /driver /subsystem:native,10.0 /entry:FxDriverEntry /guard:cf /nodefaultlib /dynamicbase /nxcompat "/out:$out\T2DFR.sys" "/libpath:$lib" "/libpath:$wdfLib" @objects wdfdriverentry.lib wdfldr.lib bufferoverflowfastfailk.lib ntoskrnl.lib hal.lib wmilib.lib usbdex.lib
exit $LASTEXITCODE
