# Start with a fresh runspace. Use Ctrl+Space at one of the suggested positions
# before running the region; Tab replaces the whole partial name in the editor.

#region @1 Inspect expanded survey packets
$packets = @'
[
  { "Packet": { "Relay Station": "Alder", "SignalDb": -42 } },
  { "Packet": { "Relay Station": "Pier", "SignalDb": -53 } }
]
'@ | ConvertFrom-Json |
    ForEach-Object { $_.Packet }

foreach ($packet in $packets) {
    # Try Ctrl+Space after Rel inside the quotes or Sig in SignalDb.
    $packet.'Relay Station'
    $packet.SignalDb
}
#endregion

#region @2 Sort the expanded readings
# Try Ctrl+Space after Sig in the sort property before running this region.
'[{"Readings":[{"Relay":"Alder","SignalDb":-42},{"Relay":"Pier","SignalDb":-53}]}]' |
    ConvertFrom-Json -AsHashtable |
    ForEach-Object -MemberName Readings |
    Sort-Object -Property SignalDb -Descending
#endregion
