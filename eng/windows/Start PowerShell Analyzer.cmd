@echo off
setlocal DisableDelayedExpansion
set "check_only="
if "%~1"=="--check-install" set "check_only=1"

for %%F in (
    PowerShellAnalyzer.App.exe
    PowerShellAnalyzer.App.dll
    PowerShellAnalyzer.App.deps.json
    PowerShellAnalyzer.App.runtimeconfig.json
    Avalonia.Base.dll
    hostfxr.dll
    hostpolicy.dll
    coreclr.dll
    System.Private.CoreLib.dll
    System.Management.Automation.dll
    Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1
    Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1
) do (
    if not exist "%~dp0%%F" (
        set "missing=%%F"
        goto incomplete
    )
    if exist "%~dp0%%F\" (
        set "missing=%%F"
        goto incomplete
    )
)

if defined check_only (
    echo PowerShell Analyzer 2026: bundled startup files found.
    exit /b 0
)

start "" /wait "%~dp0PowerShellAnalyzer.App.exe" %*
set "status=%errorlevel%"
if "%status%"=="0" exit /b 0
if "%status%"=="78" exit /b 78
echo PowerShell Analyzer exited ^(code %status%^). This ZIP already includes .NET and PowerShell. 1>&2
echo If Windows reported a missing VCRUNTIME or MSVCP DLL, see the Visual C++ x64 Redistributable link in README.md. 1>&2
goto pause_and_exit

:incomplete
echo PowerShell Analyzer 2026 could not start. 1>&2
echo Missing bundled file: %missing% 1>&2
echo Download the Windows x64 ZIP again and extract the entire archive. No separate .NET or PowerShell installation is needed. 1>&2
set "status=78"

:pause_and_exit
if not defined check_only if not "%PSA_STARTUP_NO_DIALOG%"=="1" pause
exit /b %status%
