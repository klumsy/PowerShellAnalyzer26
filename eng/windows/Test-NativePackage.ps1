#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PublishDirectory,
    [Parameter(Mandatory)] [string] $ReportDirectory,
    [ValidateRange(5, 120)] [int] $TimeoutSeconds = 45,
    [switch] $AllowArm64Host
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$osArchitecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT -or
    ($osArchitecture -ne 'X64' -and -not ($AllowArm64Host -and $osArchitecture -eq 'Arm64'))) {
    throw 'Use Windows x64 for release verification. Use -AllowArm64Host only to check x64 emulation on Windows ARM64.'
}
if ($PSVersionTable.PSEdition -ne 'Desktop' -or -not [Environment]::UserInteractive) {
    throw 'Run this check with Windows PowerShell (powershell.exe) in an interactive desktop session.'
}

$publish = (Resolve-Path -LiteralPath $PublishDirectory).ProviderPath
$results = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportDirectory)).FullName
$exe = Join-Path $publish 'PowerShellAnalyzer.App.exe'
$report = [ordered]@{
    Status = 'Failed'
    Stage = 'Check package'
    Windows = [Environment]::OSVersion.VersionString
    Architecture = $osArchitecture
    ExecutionMode = if ($osArchitecture -eq 'Arm64') { 'Windows x64 emulation' } else { 'Windows x64' }
    StartedUtc = [DateTime]::UtcNow.ToString('o')
}
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('psa-win-smoke-' + [Guid]::NewGuid().ToString('N'))
$previousProfile = $env:PSA_PROFILE_ROOT
$previousModulePath = $env:PSModulePath
$app = $null

function New-IdCondition([string] $Id) {
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
}

function Assert-X64Executable([string] $Path) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D) { throw 'Invalid DOS executable header.' }
        $reader.BaseStream.Position = 0x3C
        $offset = $reader.ReadInt32()
        if ($offset -lt 0x40 -or $offset -gt $reader.BaseStream.Length - 6) { throw 'Invalid PE offset.' }
        $reader.BaseStream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) {
            throw 'The test requires the Windows x64 package executable.'
        }
    }
    finally { $reader.Dispose() }
}

function Find-Element([System.Windows.Automation.AutomationElement] $Root, [string] $Id) {
    $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-IdCondition $Id))
}

function Wait-ForDesktop([string] $Stage, [scriptblock] $Probe) {
    $report.Stage = $Stage
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $app.Refresh()
        if ($app.HasExited) {
            throw "PowerShell Analyzer exited during '$Stage' with code $($app.ExitCode)."
        }
        try {
            $value = & $Probe
            if ($value) { return $value }
        }
        catch [System.Windows.Automation.ElementNotAvailableException] {
            # Avalonia can rebuild part of the automation tree while the runspace initializes.
        }
        Start-Sleep -Milliseconds 200
    } while ($timer.Elapsed.TotalSeconds -lt $TimeoutSeconds)
    throw "Timed out during '$Stage' ($($TimeoutSeconds)s)."
}

try {
    foreach ($file in @(
        'PowerShellAnalyzer.App.exe',
        'System.Management.Automation.dll',
        'Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1',
        'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1'
    )) {
        if (-not (Test-Path -LiteralPath (Join-Path $publish $file) -PathType Leaf)) {
            throw "The published package is missing $file."
        }
    }
    Assert-X64Executable $exe
    $report['ExecutableArchitecture'] = 'X64'
    $report['ExecutableSha256'] = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

    # Use an empty working directory and profile. Never restore the operator's workspace.
    $report.Stage = 'Launch published executable'
    $null = [IO.Directory]::CreateDirectory($sandbox)
    $env:PSA_PROFILE_ROOT = Join-Path $sandbox 'Profile'
    $env:PSModulePath = Join-Path $publish 'Modules'
    $processOptions = @{
        FilePath = $exe
        WorkingDirectory = $sandbox
        PassThru = $true
        RedirectStandardOutput = Join-Path $results 'app-stdout.log'
        RedirectStandardError = Join-Path $results 'app-stderr.log'
    }
    $app = Start-Process @processOptions
    # Windows PowerShell's Start-Process result needs a live handle before it can report an exit code.
    if ($app.Handle -eq [IntPtr]::Zero) { throw 'Could not retain a handle to the workbench process.' }

    $window = Wait-ForDesktop 'Find the native workbench window' {
        if ($app.MainWindowHandle -ne [IntPtr]::Zero -and $app.MainWindowTitle -eq 'PowerShell Analyzer 2026') {
            [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        }
    }
    if ($window.Current.ProcessId -ne $app.Id) {
        throw 'The window was not owned by the published executable.'
    }
    $report['WindowTitle'] = $window.Current.Name

    $inputBox = Wait-ForDesktop 'Find the runspace command box' {
        $element = Find-Element $window 'PsaConsoleInput'
        if ($element -and $element.Current.IsEnabled -and $element.Current.Name -eq 'Command') { $element }
    }
    $runButton = Wait-ForDesktop 'Find the runspace Run action' {
        $element = Find-Element $window 'PsaConsoleRun'
        if ($element -and $element.Current.IsEnabled -and $element.Current.Name -eq 'Run') { $element }
    }

    $report.Stage = 'Submit through Windows UI Automation'
    $command = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'NativeSmokeProbe.ps1')).TrimEnd()
    $valuePattern = $inputBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $valuePattern.SetValue($command)
    if ($valuePattern.Current.Value -ne $command) { throw 'The command box did not accept the exact command.' }
    $invokePattern = $runButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $invokePattern.Invoke()

    $expected = 'psa-native-42-Core-FileSystem'
    $result = Wait-ForDesktop 'Read evaluated output from the live transcript' {
        $condition = New-IdCondition 'PsaConsoleOutput'
        foreach ($output in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)) {
            if ($output.Current.Name -and $output.Current.Name.Trim() -eq $expected) { return $output.Current.Name.Trim() }
        }
    }
    $report['ConsoleOutput'] = $result
    $null = Wait-ForDesktop 'Wait for the runspace to become idle' {
        $element = Find-Element $window 'PsaConsoleRun'
        if ($element -and $element.Current.IsEnabled) { $element }
    }

    $report.Stage = 'Request native window close'
    $app.Refresh()
    $report['CloseRequested'] = $app.CloseMainWindow()
    if (-not $report['CloseRequested']) {
        throw 'Windows did not accept a close request for the workbench main window.'
    }
    $report.Stage = 'Wait for normal process exit'
    if (-not $app.WaitForExit(15000)) {
        throw 'The workbench did not exit within 15 seconds after the close request.'
    }
    $report['ExitCode'] = $app.ExitCode
    if ($report['ExitCode'] -ne 0) { throw "The workbench exited with code $($report['ExitCode'])." }
    $report.Status = 'Passed'
    $report.Stage = 'Complete'
    Write-Host "Native Windows package passed: $result"
}
catch {
    $report['Error'] = $_.ToString()
    throw
}
finally {
    $env:PSA_PROFILE_ROOT = $previousProfile
    $env:PSModulePath = $previousModulePath
    if ($app) {
        # Never touch an existing workbench; this Process instance is ours.
        if (-not $app.HasExited) {
            try { $app.Kill(); $null = $app.WaitForExit(5000) }
            catch { Write-Warning "Could not clean up the smoke process: $_" }
        }
        $app.Dispose()
    }
    if (Test-Path -LiteralPath $sandbox) {
        Remove-Item -LiteralPath $sandbox -Recurse -Force -ErrorAction SilentlyContinue
    }
    $report['CompletedUtc'] = [DateTime]::UtcNow.ToString('o')
    $report | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $results 'native-smoke.json') -Encoding UTF8
}
