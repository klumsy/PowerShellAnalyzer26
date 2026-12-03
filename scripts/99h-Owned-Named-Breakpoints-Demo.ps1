# Open this saved file. In Debug > Breakpoints, add either or both rules
# with Current saved script only checked:
#   Command: Write-Output
#   Variable: reading, Write; Stop Rules: exactly 2, $reading -ge 40
# Then Start Owned Script Debugger. For the variable condition, select
# Review breakpoint conditions before running and approve the exact rule.
# Continue from entry. Use Hits at each stop to see the private rule and count.

#region @1 Relay calibration
$stations = @(
    [pscustomobject]@{ Station = 'North relay'; Reading = 12 }
    [pscustomobject]@{ Station = 'Harbor relay'; Reading = 42 }
    [pscustomobject]@{ Station = 'Bench relay'; Reading = 34 }
)

foreach ($station in $stations) {
    $reading = $station.Reading
    Write-Output ([pscustomobject]@{
        Station = $station.Station
        Reading = $reading
        NeedsReview = $reading -ge 40
    })
}
#endregion
