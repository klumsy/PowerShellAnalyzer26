#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PublishDirectory,
    [switch] $RequirePackagedLauncher
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Run the batch launcher contract on Windows.' }

$publish = (Resolve-Path -LiteralPath $PublishDirectory).ProviderPath
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('psa startup preflight [' + [Guid]::NewGuid().ToString('N') + ']')
$launcher = 'Start PowerShell Analyzer.cmd'
$launcherPath = Join-Path $publish $launcher
if (-not (Test-Path -LiteralPath $launcherPath -PathType Leaf)) {
    if ($RequirePackagedLauncher) { throw "The extracted package is missing '$launcher'." }
    $launcherPath = Join-Path $PSScriptRoot $launcher
}
$management = 'Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1'
$utility = 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1'
$files = @(
    'PowerShellAnalyzer.App.exe', 'PowerShellAnalyzer.App.dll', 'PowerShellAnalyzer.App.deps.json',
    'PowerShellAnalyzer.App.runtimeconfig.json', 'Avalonia.Base.dll', 'hostfxr.dll', 'hostpolicy.dll',
    'coreclr.dll', 'System.Private.CoreLib.dll', 'System.Runtime.dll', 'System.Console.dll', 'System.Management.Automation.dll',
    'Microsoft.PowerShell.Commands.Management.dll', 'Microsoft.PowerShell.Commands.Utility.dll', $management, $utility
)

function Invoke-Preflight([int] $Expected, [string] $Witness, [string] $Mode = '--check-install') {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $env:ComSpec
    $start.Arguments = '/D /V:OFF /C ""Start PowerShell Analyzer.cmd" ' + $Mode + '"'
    $start.WorkingDirectory = $sandbox
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.EnvironmentVariables['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot"
    $start.EnvironmentVariables.Remove('DOTNET_ROOT')
    $start.EnvironmentVariables.Remove('DOTNET_ROOT_X64')
    $start.EnvironmentVariables['PSModulePath'] = $sandbox
    $start.EnvironmentVariables['PSA_STARTUP_NO_DIALOG'] = '1'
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
    Copy-Item -LiteralPath $launcherPath -Destination $sandbox
    foreach ($item in $files) {
        $target = Join-Path $sandbox $item
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        Copy-Item -LiteralPath (Join-Path $publish $item) -Destination $target
    }
    Invoke-Preflight 0 'bundled startup files found'
    foreach ($missing in @('coreclr.dll', 'System.Runtime.dll', 'System.Console.dll', 'System.Management.Automation.dll',
            'Microsoft.PowerShell.Commands.Utility.dll', $management)) {
        $target = Join-Path $sandbox $missing
        Remove-Item -LiteralPath $target
        Invoke-Preflight 78 "Missing bundled file: $missing"
        Invoke-Preflight 78 'No separate .NET or PowerShell installation is needed.'
        Invoke-Preflight 78 "Missing bundled file: $missing" '--check-runtime'
        Invoke-Preflight 78 "Missing bundled file: $missing" ''
        Copy-Item -LiteralPath (Join-Path $publish $missing) -Destination $target
    }

    foreach ($item in Get-ChildItem -LiteralPath $publish -Force) {
        Copy-Item -LiteralPath $item.FullName -Destination $sandbox -Recurse -Force
    }
    Invoke-Preflight 0 'bundled runtime check passed' '--check-runtime'
    Set-Content -LiteralPath (Join-Path $sandbox $utility) -Value 'this is not a PowerShell module manifest'
    Invoke-Preflight 0 'bundled startup files found'
    Invoke-Preflight 78 'Installing .NET or PowerShell separately will not repair it.' '--check-runtime'
    Write-Output "Verified launcher: $launcherPath"
    Write-Output 'Windows launcher names missing dependencies and detects a broken embedded engine without opening a window.'
}
finally {
    # Windows can retain a native image handle briefly after the verified child exits.
    for ($attempt = 0; (Test-Path -LiteralPath $sandbox); $attempt++) {
        try {
            Remove-Item -LiteralPath $sandbox -Recurse -Force
            break
        }
        catch [IO.IOException], [UnauthorizedAccessException] {
            if ($attempt -ge 20) { throw }
            Start-Sleep -Milliseconds 250
        }
    }
}
