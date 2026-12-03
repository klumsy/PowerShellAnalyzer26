# Try Ctrl+Space at either indicated field before executing the region.

#region @1 Filter the original station records
$readings = @(
    [pscustomobject]@{ Station = 'Alder'; 'Link State' = 'Ready'; Signal = 42 }
    [pscustomobject]@{ Station = 'Pier'; 'Link State' = 'Hold'; Signal = 53 }
)

# Complete Link State inside the filter.
$readings.PSWhere({ $_.'Link State' -eq 'Ready' }, 'First')
#endregion

#region @2 Read a field after a collection projection
$packets = @(@'
[
  { "State": "Ready", "Packet": { "Relay Station": "Alder", "Signal": 42 } },
  { "State": "Hold", "Packet": { "Relay Station": "Pier", "Signal": 53 } }
]
'@ | ConvertFrom-Json)

# Complete Relay Station after the array index.
$packets.Where({ $_.State -eq 'Ready' }).ForEach({ $_.Packet })[0].'Relay Station'
#endregion
