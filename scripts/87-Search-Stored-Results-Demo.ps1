#region @1 Relay survey with nested readings
$readings = @(0..75 | ForEach-Object {
    [pscustomobject]@{
        State = 'relay-west-{0:000}' -f $_
        Signal = $_ - 100
    }
})

[pscustomobject]@{
    Station = 'West Pier'
    Survey = [ordered]@{ "O'Brien" = $readings }
    Status = 'Ready'
}
#endregion

# In Results Explorer > Hierarchy, use Ctrl+F and type relay-west-042.
# Use Search Stored Results beside the arrows to find it without opening any live branches.
