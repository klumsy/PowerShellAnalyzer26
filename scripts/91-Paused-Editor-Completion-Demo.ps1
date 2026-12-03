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

# Nested-member demo: set F9 on the final member line below and start with F5.
# Ctrl+Space after Ne offers NextService from the last row in the stored work area.
function Invoke-StationServicePreview {
    $station = [pscustomobject]@{
        'Work area' = [pscustomobject]@{
            Rows = [object[]]@(
                [pscustomobject]@{ NextInspection = '14:00 UTC' }
                [pscustomobject]@{ NextService = '16:00 UTC' }
            )
        }
    }
    $station.'Work area'.Rows[-1].Ne # only Ne changes when you accept the suggestion
}

Invoke-StationServicePreview

# Dictionary keys: set F9 on the ${stationMap}?[...] line, then start with F5.
# Erase just 'North station', leaving ?[] intact. Ctrl+Space, Down, then Tab
# inserts 'O''Brien dock'. In the Debug Console, try ${stationMap}?[] as well.
function Invoke-StationLookup {
    $stationMap = [ordered]@{
        'North station' = [pscustomobject]@{ Region = 'West'; LatencyMs = 42 }
        "O'Brien dock" = [pscustomobject]@{ Region = 'South'; LatencyMs = 137 }
    }
    ${stationMap}?['North station'] # no lookup runs while you complete the key
}

Invoke-StationLookup

# Argument choices: break on the call below, then replace 'Harbor' with No.
# Ctrl+Space, then Tab inserts 'North Ridge', leaving the running call untouched.
# Alternatively step into Show-StationStatus and select its caller in Call Stack.
# In the caller's Debug Console or private Immediate pane, try:
# Show-StationStatus -Site No
function Show-StationStatus {
    param(
        [Alias('Site')]
        [ValidateSet('Harbor', 'North Ridge', "O'Brien dock")]
        [string] $Station
    )

    [pscustomobject]@{ Station = $Station; State = 'Ready' }
}

Show-StationStatus -Site 'Harbor' # keep this comment
