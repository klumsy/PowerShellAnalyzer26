# Before running, put the caret after Lat in the final quoted property.
# Ctrl+Space offers Latency seconds through the filter, sort and row limit.
# Try the same pipeline in the command bar. Accepting a field does not run it.

#region @1 Sort filtered relay readings by a calculated property
$readings = @(
    [pscustomobject]@{ Station = 'North relay'; LatencyMs = 28 }
    [pscustomobject]@{ Station = 'Harbor'; LatencyMs = 64 }
    [pscustomobject]@{ Station = 'Relay 07'; LatencyMs = 146 }
)

$readings |
    Select-Object -Property Station, @{ Name = 'Latency seconds'; Expression = { $_.LatencyMs / 1000 } } |
    Where-Object -Property 'Latency seconds' -gt 0.040 |
    Sort-Object -Property Station |
    Select-Object -First 5 |
    Sort-Object -Property 'Latency seconds' -Descending
#endregion

#region @2 Inspect the first row of a saved projection
$relaySample = @(
    [pscustomobject]@{ Station = 'North relay'; LatencyMs = 28 }
    [pscustomobject]@{ Station = 'Harbor'; LatencyMs = 64 }
    [pscustomobject]@{ Station = 'Relay 07'; LatencyMs = 146 }
)

$relaySummary = @(
    $relaySample |
        Select-Object -Property Station, @{ Name = 'Latency seconds'; Expression = { $_.LatencyMs / 1000 } } |
        Sort-Object -Property Station |
        Select-Object -First 2
)
# Before running, try Ctrl+Space after Lat in the quoted member name.
$relaySummary[0].'Latency seconds'
#endregion
