#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SmokeExecutable,
    [Parameter(Mandatory)][string]$ReportDirectory,
    [switch]$AllowClipboardReplacement
)

$ErrorActionPreference = 'Stop'
if (!$AllowClipboardReplacement) {
    throw 'Use an isolated Windows desktop session and pass -AllowClipboardReplacement to test the system clipboard.'
}
if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') {
    throw 'Run this check in Windows PowerShell in STA mode.'
}

$executable = (Resolve-Path -LiteralPath $SmokeExecutable).ProviderPath
$report = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportDirectory)).FullName
$fixtures = Join-Path $report 'Fixtures'
if (Test-Path -LiteralPath $fixtures) { throw 'Use a fresh file clipboard report directory.' }
$source = [IO.Directory]::CreateDirectory((Join-Path $fixtures 'External')).FullName
$intake = [IO.Directory]::CreateDirectory((Join-Path $fixtures 'Workspace/Intake')).FullName
$fileName = 'Relay [north].ps1'
$folderName = 'Layout pack'
$sourceFile = Join-Path $source $fileName
$sourceFolder = [IO.Directory]::CreateDirectory((Join-Path $source $folderName)).FullName
$null = [IO.Directory]::CreateDirectory((Join-Path $sourceFolder 'Empty'))
[IO.File]::WriteAllText($sourceFile, "throw 'A paste must not execute this script'")
[IO.File]::WriteAllText((Join-Path $sourceFolder 'Settings.psd1'), "@{ Mode = 'Day' }")

Add-Type -AssemblyName System.Windows.Forms
$inputItems = New-Object System.Collections.Specialized.StringCollection
$null = $inputItems.Add($sourceFile)
$null = $inputItems.Add($sourceFolder)
try {
    [Windows.Forms.Clipboard]::SetFileDropList($inputItems)
    $argument = '"' + $report + '" --file-clipboard'
    $process = Start-Process -FilePath $executable -ArgumentList $argument -NoNewWindow -PassThru
    $null = $process.Handle
    if (!$process.WaitForExit(120000)) {
        $process.Kill()
        throw 'File clipboard desktop smoke exceeded 120 seconds.'
    }
    if ($process.ExitCode -ne 0) { throw "File clipboard desktop smoke failed with exit $($process.ExitCode)." }
    $workbench = Get-Content -LiteralPath (Join-Path $report 'desktop-smoke.json') -Raw | ConvertFrom-Json
    $expected = @((Join-Path $intake $folderName), (Join-Path $intake $fileName))
    $observed = [Windows.Forms.Clipboard]::GetFileDropList()
    $appPaths = @($workbench.FileClipboard.ExportedPaths)
    if ($workbench.Status -ne 'Passed' -or $workbench.Scenario -ne 'Native file clipboard' -or
        $appPaths.Count -ne $expected.Count -or $observed.Count -ne $expected.Count) {
        throw 'The application and native clipboard did not report the two expected file items.'
    }
    for ($i = 0; $i -lt $expected.Count; $i++) {
        if (![string]::Equals($observed[$i], $expected[$i], [StringComparison]::Ordinal) -or
            ![string]::Equals($appPaths[$i], $expected[$i], [StringComparison]::Ordinal)) {
            throw "The outgoing native file list did not match the expected selection in slot $i."
        }
    }
    [ordered]@{
        Status = 'Passed'
        Inbound = 'Windows Forms file drop list'
        Outbound = 'Independent Windows Forms file drop list after workbench exit'
        ExactPathsAfterExit = $true
        Items = @($folderName, $fileName)
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $report 'file-clipboard-after-exit.json') -Encoding UTF8
    Write-Output 'Verified native file and folder clipboard transfer in both directions.'
}
finally {
    [Windows.Forms.Clipboard]::Clear()
}
