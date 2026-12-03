#requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ReportDirectory)

$ErrorActionPreference = 'Stop'
$report = Get-Content -LiteralPath (Join-Path $ReportDirectory 'desktop-smoke.json') -Raw | ConvertFrom-Json
if ($report.Status -ne 'Passed' -or $report.ExplorerTransfer.ClipboardSha256 -notmatch '^[A-Fa-f0-9]{64}$') {
    throw 'The desktop smoke run did not record a verified Explorer clipboard digest.'
}

$text = Get-Clipboard -Raw
if ([string]::IsNullOrEmpty($text)) { throw 'The Explorer clipboard is empty after workbench exit.' }
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-', '')
}
finally { $sha.Dispose() }

$passed = $hash -eq $report.ExplorerTransfer.ClipboardSha256
[ordered]@{
    Status = if ($passed) { 'Passed' } else { 'Failed' }
    ExactTextAfterExit = $passed
    Rows = @($text -split '\r?\n').Count
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $ReportDirectory 'explorer-clipboard-after-exit.json') -Encoding UTF8
if (!$passed) { throw 'The guest clipboard did not preserve the exact Explorer path text after workbench exit.' }
Write-Output 'Explorer clipboard retained exact path text after workbench exit.'
