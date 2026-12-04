#region @1 Ticket outcomes: choose Stacked column or Stacked bar
@(
    [pscustomobject]@{ Month = 'Jan'; Resolved = 72; Queued = 16; Escalated = 3 }
    [pscustomobject]@{ Month = 'Feb'; Resolved = 78; Queued = 12; Escalated = 5 }
    [pscustomobject]@{ Month = 'Mar'; Resolved = 91; Queued = 18 }
    [pscustomobject]@{ Month = 'Apr'; Resolved = 87; Queued = 11; Escalated = 0 }
    [pscustomobject]@{ Month = 'May'; Resolved = 98; Queued = 14; Escalated = 6 }
    [pscustomobject]@{ Month = 'Jun'; Resolved = 104; Queued = 10; Escalated = 4 }
) | Out-PSAchart
#endregion

#region @2 Uneven sample times: choose Scatter or Line
@(
    [pscustomobject]@{ Label = 'Warmup'; X = 0.75; Y = 24 }
    [pscustomobject]@{ Label = 'First sweep'; X = 4.5; Y = 43 }
    [pscustomobject]@{ Label = 'Midpoint'; X = 18.2; Y = 49 }
    [pscustomobject]@{ Label = 'Final sweep'; X = 41.5; Y = 58 }
) | Out-PSAchart
#endregion

#region @3 Relay capacity: choose Bubble (X = latency, Y = throughput, Size = traffic)
@(
    [pscustomobject]@{ Name = 'Cove'; X = 7; Y = 84; Size = 625 }
    [pscustomobject]@{ Name = 'Ridge'; X = 18; Y = 52; Size = 144 }
    [pscustomobject]@{ Name = 'Idle'; X = 24; Y = 22; Size = 0 }
    [pscustomobject]@{ Name = 'Jetty'; X = 9; Y = 71; Size = 324 }
    [pscustomobject]@{ Name = 'Quay'; X = 26; Y = 37; Size = 64 }
) | Out-PSAchart
#endregion

#region @4 Sensor deviations: choose Heat map
@(
    [pscustomobject]@{ Name = 'North'; Site = 'Ridge'; Supply = -5; Return = 9; Reserve = 6 }
    [pscustomobject]@{ Name = 'South'; Site = 'Quay'; Return = 0; Reserve = 2 }
    [pscustomobject]@{ Name = 'North'; Site = 'Cove'; Supply = 8; Return = 5; Reserve = 3 }
    [pscustomobject]@{ Name = 'East'; Site = 'Jetty'; Supply = 2; Return = -1; Reserve = 4 }
) | Out-PSAchart
#endregion

#region @5 Chart later rows from a captured fleet survey
# Open Results Explorer, group by District and sort by LatencyMs. Use File >
# Chart Grouped Results and Next or Start row 65. Choose Name and LatencyMs,
# then use Chart > Data to inspect one original relay without running again.
foreach ($sample in 1..84) {
    [pscustomobject]@{
        Name = 'Relay {0:00}' -f $sample
        District = @('North', 'Harbor', 'Ridge')[$sample % 3]
        LatencyMs = 11 + (17 * $sample % 47)
        Backlog = if ($sample % 7) { 3 * $sample % 13 }
    }
}
#endregion
