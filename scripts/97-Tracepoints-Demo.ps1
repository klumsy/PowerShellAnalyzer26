function Invoke-StationScan {
    param([pscustomobject]$Probe)

    $station = [string]$Probe.Station
    $latencyMs = [int]$Probe.LatencyMs
    $state = if ($latencyMs -gt 100) { 'Degraded' } else { 'Healthy' }

    # TRACEPOINT: set F9 on the next line, then configure station, latencyMs, state.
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
