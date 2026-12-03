function Invoke-StationScan {
    param([pscustomobject]$Probe)

    $station = [string]$Probe.Station
    $latencyMs = [int]$Probe.LatencyMs
    $state = if ($latencyMs -gt 100) { 'Degraded' } else { 'Healthy' }

    # TRACEPOINT: on the next line, press Alt+F9 and add a tracepoint.
    # Captures: $Probe.Station, $Probe.LatencyMs, state
    # Message: {0} | {1} ms | {2}  (check Insert captures into message)
    [pscustomobject]@{
        Station = $station
        LatencyMs = $latencyMs
        State = $state
    }
}

#region @1 Run the station scan
@(
    [pscustomobject]@{ Station = 'North Ridge'; LatencyMs = 28 }
    [pscustomobject]@{ Station = 'Harbor'; LatencyMs = 64 }
    [pscustomobject]@{ Station = 'Relay 07'; LatencyMs = 146 }
) | ForEach-Object { Invoke-StationScan $_ }
#endregion
