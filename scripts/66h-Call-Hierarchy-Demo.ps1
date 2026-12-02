# Browse Search > Call Hierarchy on Invoke-RelayAudit or any of the commands below.

function Get-RelaySample {
    [pscustomobject]@{ Station = 'North'; LatencyMs = 42 }
}

function Test-RelayThreshold {
    param([int] $Limit = 50)
    $sample = Get-RelaySample
    $sample.LatencyMs -lt $Limit
}

function Write-RelayReport {
    $sample = Get-RelaySample
    [pscustomobject]@{
        Station = $sample.Station
        WithinLimit = Test-RelayThreshold
    }
}

function Invoke-RelayAudit {
    Test-RelayThreshold -Limit 30
    Test-RelayThreshold -Limit 60
    Write-RelayReport
}

#region @1 Relay audit
Invoke-RelayAudit
#endregion
