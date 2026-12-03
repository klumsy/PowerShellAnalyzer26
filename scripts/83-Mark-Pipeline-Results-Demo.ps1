# Use Results Explorer after running this file. Mark non-adjacent rows with Space.
# Sort by P95Ms or filter to one zone; your marked outputs remain in the review.
# Store in Variable as $picked, then run: $picked | Select-Object Name, P95Ms

#region @1 Service readings
@(
    [pscustomobject]@{ Name = 'Harbor Gateway'; Zone = 'North'; P95Ms = 42; Trace = @{ Route = '/v2/inventory'; Status = 200 } }
    [pscustomobject]@{ Name = 'Depot Workers'; Zone = 'Central'; P95Ms = 184; Trace = @{ Route = '/v2/jobs'; Status = 503 } }
    [pscustomobject]@{ Name = 'Station Index'; Zone = 'North'; P95Ms = 63; Trace = @{ Route = '/v2/catalog'; Status = 200 } }
    [pscustomobject]@{ Name = 'Field Cache'; Zone = 'South'; P95Ms = 31; Trace = @{ Route = '/v2/cache'; Status = 200 } }
    [pscustomobject]@{ Name = 'Route Planner'; Zone = 'South'; P95Ms = 121; Trace = @{ Route = '/v2/routes'; Status = 504 } }
)
#endregion

#region @2 Compare before and after a calibration
# Mark both outputs with Space, then choose Marked > Compare in Results Explorer.
[pscustomobject]@{
    Name = 'Harbor relay / before'
    Status = 'Awaiting calibration'
    Reading = 41
    Calibration = [ordered]@{ 'west spare' = 'Ready'; Tolerance = 0.15; Samples = @(12, 15) }
    Legacy = 'Manual reset'
}
[pscustomobject]@{
    Name = 'Harbor relay / after'
    Status = 'Calibrated'
    Reading = '41'
    Calibration = [ordered]@{ 'west spare' = 'Replaced'; Tolerance = 0.07; Samples = @(12, 18, 21) }
    Reviewed = $true
}
#endregion
