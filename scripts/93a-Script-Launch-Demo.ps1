# Open this file and choose Debug > Debug with Arguments.
# Named: {"Station":"North Ridge","DryRun":true}
# Positional: [15]
# Choose any existing working directory and set a breakpoint on the final $report line.
# Name the settings "Harbor dry run" and choose Save profile. After reopening,
# select that profile, click Load, then choose Debug to stop with the same arguments.
# Restart from the stop to see the same values, then Continue to inspect the result.
[CmdletBinding(PositionalBinding = $false)]
param(
    [string] $Station = 'South Relay',
    [Parameter(Position = 0)][ValidateRange(1, 60)][int] $Interval = 10,
    [switch] $DryRun
)

$report = [pscustomobject]@{
    Station = $Station
    IntervalMinutes = $Interval
    Mode = if ($DryRun) { 'Preview' } else { 'Survey' }
    WorkingDirectory = (Get-Location).ProviderPath
    ScriptDirectory = $PSScriptRoot
}

$report
