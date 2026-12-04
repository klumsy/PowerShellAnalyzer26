# Try Ctrl+Space after $pier[0]. in the first region before running anything.
# Only the selected row has Packet and PierChannel. NorthFrequency belongs to another row.

#region @1 Inspect one station without executing the survey
$readings = @(
    [pscustomobject]@{ Station = 'Alder Ridge'; NorthFrequency = 149.6 }
    [pscustomobject]@{ Station = 'North Pier'; PierChannel = 6; Packet = @{ 'Signal dB' = 53; Mode = 'Relay' } }
    [pscustomobject]@{ Station = 'Harbor Gate'; GateState = 'Standby' }
)

$pier = @($readings | Select-Object -Index 1)
$pier[0].Packet.'Signal dB'
#endregion

#region @2 Sample one record through the pipeline
# Run @1 first or run this example as its own selection after setting $readings.
$readings | Select-Object -Skip 1 -First 1 | Select-Object Station, PierChannel
#endregion
