# Try Ctrl+Space on the field in the loop before running the region.
# To try pipeline completion, replace the loop with:
# $captured | Sort-Object Station | Select-Object -Property Station

#region @1 Read a literal field survey
$captured = @(
    [pscustomobject]@{ Station = 'Alder'; Reading = @{ 'Signal dB' = 42 } }
    [pscustomobject]@{ Station = 'Pier'; Reading = @{ 'Signal dB' = 53 } }
)

foreach ($sample in $captured) {
    $sample.Reading.'Signal dB'
}
#endregion
