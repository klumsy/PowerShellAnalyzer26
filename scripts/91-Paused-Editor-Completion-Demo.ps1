# Set a breakpoint on the $station.Ne line with F9, then start this saved file with F5.
# At the stop, place the editor caret just after Ne and press Ctrl+Space.
# You can also replace Ne with a shorter prefix or erase it after the dot.
# PowerShell suggests NextReport from this frame. Tab edits the buffer only.
# To see NextInspection on the second visit, close the first popup without editing and continue.
function Invoke-StationPreview($record) {
    $station = $record
    $station.Ne # keep this comment
}

function Invoke-StationRound {
    $station = [pscustomobject]@{ NextShift = 'Caller scope' }
    Invoke-StationPreview ([pscustomobject]@{ Name = 'North Ridge'; NextReport = '14:00 UTC' })
    Invoke-StationPreview ([pscustomobject]@{ Name = 'Harbor'; NextInspection = '16:00 UTC' })
}

Invoke-StationRound

# Static-member demo: set F9 on the next [Math] line, then run this saved file with F5.
# At the stop, replace Max with Po. Press Ctrl+Space, then Tab to accept Pow.
# Notice that (2, 3) and this line's comment remain, and execution is still paused.
function Invoke-StaticProjection {
    [Math]::Max(2, 3) # keep the arguments
}

Invoke-StaticProjection

# Array-member demo: set F9 on the $stations[-1].Ne line, then start with F5.
# Ctrl+Space after Ne offers NextInspection, not the first station's NextReport.
function Invoke-LastStationPreview {
    $stations = [object[]]@(
        [pscustomobject]@{ Name = 'North Ridge'; NextReport = '14:00 UTC' }
        [pscustomobject]@{ Name = 'Harbor'; NextInspection = '16:00 UTC' }
    )
    $stations[-1].Ne # keep the index and this comment
}

Invoke-LastStationPreview
