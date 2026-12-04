# In region @1, put the caret after Rel in 'Relay Station' and press Ctrl+Space.
# In region @2, put the caret after Sig in SignalDb to complete the sort property.

#region @1 Read stored packet fields inside parallel workers
@'
[
  { "Packet": { "Relay Station": "Alder", "SignalDb": -42, "Channels": [12, 18] } },
  { "Packet": { "Relay Station": "Pier", "SignalDb": -53, "Channels": [12, 21] } }
]
'@ | ConvertFrom-Json | ForEach-Object -Parallel {
    $station = $PSItem.Packet.'Relay Station'
    [pscustomobject]@{
        Station  = $station
        SignalDb = $_.Packet.SignalDb
        Channels = $_.Packet.Channels
    }
} -ThrottleLimit 2
#endregion

#region @2 Complete a downstream sort after a parallel projection
@'
[
  { "Packet": { "Relay Station": "Alder", "SignalDb": -42, "Channels": [12, 18] } },
  { "Packet": { "Relay Station": "Pier", "SignalDb": -53, "Channels": [12, 21] } }
]
'@ | ConvertFrom-Json |
    ForEach-Object -Parallel { $_.Packet } |
    Sort-Object -Property SignalDb -Descending
#endregion
