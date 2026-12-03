param([ValidateRange(1, 100000)] [int] $Count = 50000)

# Open Results Explorer, group by Lane, and sort by Sequence during the run.
# Expand one group, select a reading, and change sort direction to track the same object.
# Use Page Up/Down in a cell to browse readings. Ctrl+Home/End (Cmd on macOS)
# jumps to the edges of the displayed grid without expanding other groups.
$lanes = 'Beacon', 'Relay', 'Harbor', 'Ridge'
for ($index = 0; $index -lt $Count; $index++) {
    if ($index % 512 -eq 0) {
        Write-Progress -Activity 'Capturing live sensor rows' -Status "$index of $Count" -PercentComplete ([int](100 * $index / $Count))
    }
    [pscustomobject]@{
        Sequence = $index
        Lane     = $lanes[$index % $lanes.Count]
        Reading  = (300 + $index * 13 % 450) / 10.0
        Status   = if ($index % 17 -eq 0) { 'Review' } else { 'Ready' }
    }
}
Write-Progress -Activity 'Capturing live sensor rows' -Completed
