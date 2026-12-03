# Before running this file, put the caret after Sig in the foreach condition.
# Ctrl+Space then Tab completes SignalDb from the results of the function above.
# Ctrl+1 runs the region and outputs the stations above the signal threshold.

#region @1 Complete each relay in a foreach loop
function Get-PSADemoRelaySurvey {
    [pscustomobject]@{
        Station = 'Alder Bay'
        Survey = @{ Readings = @([pscustomobject]@{ SignalDb = 42; NoiseFloor = 8 }) }
    }
    [pscustomobject]@{
        Station = 'North Pier'
        Survey = @{ Readings = @([pscustomobject]@{ SignalDb = 19; NoiseFloor = 12 }) }
    }
}

$relays = @(Get-PSADemoRelaySurvey)
foreach ($relay in $relays) {
    if ($relay.Survey.Readings[0].SignalDb -ge 30) {
        $relay
    }
}
#endregion
