# Set a breakpoint on $average below and press F5, or open the saved script
# with Debug > Start Owned Script Debugger to see the previews at entry.
param(
    [int[]]$Readings = @(7, 12, 19, 23, 31, 32, 36, 41, 43, 51),
    [object[]]$Stations = @('Pier, East', "West`tdock", $null, $true),
    [string[]]$Warnings = @()
)

$average = ($Readings | Measure-Object -Average).Average
[pscustomobject]@{
    Average = $average
    Readings = $Readings.Count
    Warnings = $Warnings.Count
}
