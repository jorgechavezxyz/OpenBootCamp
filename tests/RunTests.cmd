@echo off
rem Builds the app's sources with tests\Tests.cs into tests\bin\tests.exe and runs it.
rem Exit code = number of failed checks (0 = all passed).
setlocal
set ROOT=%~dp0..
if not exist "%~dp0bin" mkdir "%~dp0bin"
copy /y "%ROOT%\third-party\HidSharp\HidSharp.dll" "%~dp0bin\" >nul
copy /y "%ROOT%\third-party\NAudio\NAudio.Core.dll" "%~dp0bin\" >nul
copy /y "%ROOT%\third-party\NAudio\NAudio.Wasapi.dll" "%~dp0bin\" >nul
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:exe /platform:x64 /main:OpenBootCampTests "/out:%~dp0bin\tests.exe" ^
 /reference:System.Management.dll /reference:System.Core.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:Microsoft.VisualBasic.dll ^
 /reference:System.ServiceProcess.dll /reference:System.Web.Extensions.dll /reference:"%ROOT%\third-party\HidSharp\HidSharp.dll" ^
 /reference:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\netstandard\v4.0_2.0.0.0__cc7b13ffcd2ddd51\netstandard.dll" ^
 /reference:"%ROOT%\third-party\NAudio\NAudio.Core.dll" /reference:"%ROOT%\third-party\NAudio\NAudio.Wasapi.dll" ^
 /reference:"%WINDIR%\System32\WinMetadata\Windows.Devices.winmd" /reference:"%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd" ^
 /reference:"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.WindowsRuntime.dll" ^
 /reference:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll" ^
 "%ROOT%\src\*.cs" "%~dp0Tests.cs"
if errorlevel 1 exit /b 100
"%~dp0bin\tests.exe"
exit /b %errorlevel%
