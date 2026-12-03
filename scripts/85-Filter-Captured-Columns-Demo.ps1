# Run @1, group by Sector, then open Filter > Column filters in Results Explorer.
# In Signal, uncheck the text and Missing choices to keep only numeric 1.
# In Status, keep Ready and clear Hold; Apply filters once to combine both choices.
# Try the ordinary text filter for Harbor. Clear filter removes both kinds of filters.
# Alternatively, right-click a Signal cell (or press Shift+F10 on it) and choose
# Filter This Column > Keep Only This Value. Compare text '1' with numeric 1.
# Run @2 for a capture that exceeds the exact-choice limit. In LatencyMs, choose
# Number range with lower 510 and upper 530. In CapturedAt, use Date range with
# 2026-03-14T08:00:00Z through 2026-03-14T08:15:00Z. Apply both to get 16 rows.
# Right-click a visible LatencyMs value and exclude it without changing the bounds.

#region @1 Relay status
[pscustomobject]@{ Name = 'Harbor';       Sector = 'North'; Status = 'Ready'; Signal = 1 }
[pscustomobject]@{ Name = 'Harbor text';  Sector = 'North'; Status = 'Ready'; Signal = '1' }
[pscustomobject]@{ Name = 'Harbor spare'; Sector = 'South'; Status = 'Hold';  Signal = 1 }
[pscustomobject]@{ Name = 'Ridge';        Sector = 'South'; Status = 'Ready'; Signal = 1 }
[pscustomobject]@{ Name = 'Cliff';        Sector = 'North'; Status = 'Ready' }
#endregion

#region @2 Relay measurement ranges
$start = [datetimeoffset]'2026-03-13T23:30:00Z'
foreach ($sample in 1..540) {
    [pscustomobject]@{
        Relay = 'Relay-{0:000}' -f $sample
        Sector = @('East', 'West')[$sample % 2]
        LatencyMs = $sample
        CapturedAt = $start.AddMinutes($sample)
    }
}
# Same display as a number, but it is text and is excluded by Number range.
[pscustomobject]@{ Relay = 'Imported label'; Sector = 'East'; LatencyMs = '520'; CapturedAt = $start.AddMinutes(520) }
#endregion
