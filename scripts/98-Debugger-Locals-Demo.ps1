function Invoke-StationReading {
    param([string]$Station, [int]$Duration)

    $latencyMs = 0
    $state = 'Sampling'
    $stationInfo = [pscustomobject]@{ Region = 'West'; Station = $Station }
    $null = $state # Breakpoint 1: starting values

    $latencyMs = $Duration
    $state = if ($latencyMs -gt 100) { 'Degraded' } else { 'Online' }
    $null = $state # Breakpoint 2: changed values

    [pscustomobject]@{
        Station   = $stationInfo.Station
        Region    = $stationInfo.Region
        LatencyMs = $latencyMs
        State     = $state
    }
}

Invoke-StationReading -Station 'Harbor' -Duration 42
Invoke-StationReading -Station 'Summit' -Duration 137
