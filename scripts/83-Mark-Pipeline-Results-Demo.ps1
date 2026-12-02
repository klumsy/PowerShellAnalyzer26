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
