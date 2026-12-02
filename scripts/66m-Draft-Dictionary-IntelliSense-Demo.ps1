# This region also works as an unexecuted editor draft. Remove the second key or
# part of the final member, then use Ctrl+Space. Tab replaces just that token.
#region @1 Relay inventory
$relayInventory = [ordered]@{
    'Relay stations' = @{
        "O'Brien" = 17
        'North Ridge' = 22
    }
}
$relayInventory['Relay stations']['O''Brien']
#endregion

#region @2 Backup record
$backupInventory = [ordered]@{
    Backup = [pscustomobject]@{
        LatencyMs = 42
        Status = 'Ready'
    }
}
$backupInventory['Backup'].LatencyMs
#endregion
