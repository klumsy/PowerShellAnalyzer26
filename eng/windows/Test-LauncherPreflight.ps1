#requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $PublishDirectory)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Run the batch launcher contract on Windows.' }

$publish = (Resolve-Path -LiteralPath $PublishDirectory).ProviderPath
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('psa startup preflight ' + [Guid]::NewGuid().ToString('N'))
$launcher = 'Start PowerShell Analyzer.cmd'
$management = 'Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1'
$utility = 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1'
$files = @(
    'PowerShellAnalyzer.App.exe', 'PowerShellAnalyzer.App.dll', 'PowerShellAnalyzer.App.deps.json',
    'PowerShellAnalyzer.App.runtimeconfig.json', 'Avalonia.Base.dll', 'hostfxr.dll', 'hostpolicy.dll',
    'coreclr.dll', 'System.Private.CoreLib.dll', 'System.Management.Automation.dll', $management, $utility
)

function Invoke-Preflight([int] $Expected, [string] $Witness) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $env:ComSpec
    $start.Arguments = '/D /V:OFF /C ""Start PowerShell Analyzer.cmd" --check-install"'
    $start.WorkingDirectory = $sandbox
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(10000)) {
            $process.Kill()
            throw 'The launcher preflight did not exit.'
        }
        $text = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne $Expected -or -not $text.Contains($Witness)) {
            throw "Expected exit $Expected and '$Witness', got $($process.ExitCode): $text"
        }
    }
    finally { $process.Dispose() }
}

try {
    $null = [IO.Directory]::CreateDirectory($sandbox)
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $launcher) -Destination $sandbox
    foreach ($item in $files) {
        $target = Join-Path $sandbox $item
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        Copy-Item -LiteralPath (Join-Path $publish $item) -Destination $target
    }
    Invoke-Preflight 0 'bundled startup files found'
    foreach ($missing in @('coreclr.dll', 'System.Management.Automation.dll', $management)) {
        $target = Join-Path $sandbox $missing
        Remove-Item -LiteralPath $target
        Invoke-Preflight 78 "Missing bundled file: $missing"
        Invoke-Preflight 78 'No separate .NET or PowerShell installation is needed.'
        Copy-Item -LiteralPath (Join-Path $publish $missing) -Destination $target
    }
    Write-Output 'Windows launcher preflight reports incomplete .NET and PowerShell payloads.'
}
finally {
    if (Test-Path -LiteralPath $sandbox) { Remove-Item -LiteralPath $sandbox -Recurse -Force }
}
