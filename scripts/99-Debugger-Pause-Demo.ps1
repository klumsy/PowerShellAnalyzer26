[CmdletBinding()]
param(
    [ValidateRange(1, 30000)]
    [int] $DelayMilliseconds = 1500
)

# Run with F5 and no breakpoints. While a reading is collecting, choose Debug > Pause.
# Inspect $reading before the next assignment, then use F10 and F5.
$stations = 'North Beacon', 'Harbor Relay', 'Cedar Ridge', 'West Pier', 'Summit Base', 'Delta Tower'
$latencies = 42, 76, 123, 51, 88, 39

#region Sensor sweep
for ($index = 0; $index -lt $stations.Count; $index++) {
    $reading = [pscustomobject]@{
        Station   = $stations[$index]
        LatencyMs = $latencies[$index]
        State     = 'Collecting'
    }

    Write-Progress -Activity 'Sensor sweep' -Status $reading.Station -PercentComplete (100 * $index / $stations.Count)
    Start-Sleep -Milliseconds $DelayMilliseconds

    $reading.State = if ($reading.LatencyMs -ge 100) { 'Degraded' } else { 'Ready' }
    $reading
}
Write-Progress -Activity 'Sensor sweep' -Completed
#endregion
