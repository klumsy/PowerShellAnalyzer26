# Before running, put the caret inside a quoted lookup key or after Signal and
# press Ctrl+Space. Tab completes exactly that token and keeps the suffix.

#region @1 Build a lookup of relay records by survey zone
function Get-EstuaryRelay {
    [pscustomobject]@{ Zone = 'North Bay'; Relay = 'Beacon'; Link = @{ Channel = 12 } }
    [pscustomobject]@{ Zone = 'North Bay'; Relay = 'Alder'; Link = @{ Channel = 14; 'Signal Strength' = -42 } }
    [pscustomobject]@{ Zone = 'Fisher''s Point'; Relay = 'Pier'; Link = @{ Channel = 18 } }
}

$relaysByZone = Get-EstuaryRelay | Group-Object -Property Zone -AsHashTable
$relaysByZone['North Bay'][1].Link['Signal Strength']
#endregion

#region @2 Inspect the exact group back in Results Explorer
$relaysByZone['Fisher''s Point'] | Select-Object Zone, Relay, Link
#endregion
