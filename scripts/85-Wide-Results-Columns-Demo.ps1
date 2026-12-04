#region @1 Inspect a wide telemetry table
# Expand the group for these records and select a station.
# Ctrl/Cmd+G, type CalibrationState, then Enter to jump to the far column.
# Ctrl/Cmd+Shift+C copies that cell. Properties stays on the same station.
$stations = 'North Beacon', 'Pilot Pier', 'Alder Point', 'South Dock'
for ($index = 0; $index -lt $stations.Count; $index++) {
    [pscustomobject]@{
        Station          = $stations[$index]
        Zone             = ('Coast', 'Harbor')[$index % 2]
        LastReadingDb    = -42 - (7 * $index)
        SampleRateHz     = 60 + (2 * $index)
        Band             = ('VHF', 'UHF')[$index % 2]
        LatencyMs        = 18 + (4 * $index)
        Firmware         = '3.4.{0}' -f $index
        StationOwner     = ('Operations', 'Field Lab')[$index % 2]
        BatteryPercent   = 93 - (11 * $index)
        PowerSource      = ('Solar', 'Mains')[$index % 2]
        PacketLoss       = [decimal]$index / 10
        LastService      = '2026-11-{0:D2}' -f (9 + $index)
        CalibrationState = ('Verified', 'Needs review')[$index % 2]
    }
}
#endregion
