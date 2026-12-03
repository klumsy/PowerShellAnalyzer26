# Before running, put the caret after Sig in 'Signal Strength' and press Ctrl+Space.
# IntelliSense composes the literal input rows with the new Telemetry record.

#region @1 Map coastal relay telemetry
$mappedRelays = @(
    [pscustomobject]@{ Relay = 'Beacon'; Link = @{ 'Signal Strength' = -38; Channel = 12 } }
    [pscustomobject]@{ Relay = 'Alder'; Link = @{ 'Signal Strength' = -42; Channel = 14 } }
) | ForEach-Object {
    [pscustomobject]@{
        Relay = $_.Relay
        Telemetry = [pscustomobject]@{ Radio = $_.Link; Unit = 'dBm' }
    }
}

$mappedRelays[0].Telemetry.Radio.'Signal Strength'
$mappedRelays
#endregion

#region @2 Inspect the mapped telemetry in Results Explorer
$mappedRelays | Select-Object -ExpandProperty Telemetry
#endregion

#region @3 Complete a compound filter and a nested sort key
# Try Ctrl+Space inside the signal member or after Ch in Channel before running.
@(
    [pscustomobject]@{ Relay = 'Alder'; Online = $true; Link = @{ 'Signal Strength' = -66; Channel = 14 } }
    [pscustomobject]@{ Relay = 'Beacon'; Online = $true; Link = @{ 'Signal Strength' = -38; Channel = 12 } }
    [pscustomobject]@{ Relay = 'North Pier'; Online = $false; Link = @{ 'Signal Strength' = -31; Channel = 9 } }
    [pscustomobject]@{ Relay = 'Breakwater'; Online = $true; Link = @{ 'Signal Strength' = -54; Channel = 14 } }
) | Where-Object {
    $_.Online -and ($_.Link.'Signal Strength' -gt -60)
} | Sort-Object -Descending -Stable -Property { $_.Link.Channel }, Relay
#endregion
