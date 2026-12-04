#region @1 Nested process and system properties
$proc = Get-Process | Sort-Object CPU -Descending | Select-Object -First 1

[pscustomobject]@{
    Snapshot = [datetime]::UtcNow
    Process = $proc
    Machine = [pscustomobject]@{
        Name = [Environment]::MachineName
        OS = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
        Framework = [System.Runtime.InteropServices.RuntimeInformation]::FrameworkDescription
    }
    Release = [pscustomobject]@{
        Name = "PowerShell Analyzer 2026"
        Build = 20260315
        IsPreview = $true
    }
    Tags = @("property-grid", "nested-object", "demo")
}
#endregion

#region @2 Baseline station readings
# Pin Reading from its Properties row menu. It stays at the top after Ctrl+3.
# Or choose Keep Capture Open from the Properties header menu, move that
# window aside, and run Ctrl+3. The capture still shows this original reading.
[pscustomobject]@{
    Name     = "Harbor baseline"
    State    = "Stable"
    Reading  = 23
    Location = "West Dock"
    Retired  = "North sensor"
}
#endregion

#region @3 Latest station readings
[pscustomobject]@{
    Name     = "Harbor latest"
    State    = "Stable"
    Reading  = 37
    Location = "West Dock"
    Alerts   = 2
}
#endregion

#region @4 Complete nested record fields before running the script
# Put the caret after Lat in LatencyMs, then press Ctrl+Space.
# To also see 'Last Reading', request completion after La instead.
$telemetryDraft = [pscustomobject]@{
    Station = 'North Ridge'
    Router = [pscustomobject]@{
        LatencyMs = 42
        'Last Reading' = 41
    }
}
$telemetryDraft.Router.LatencyMs
#endregion

#region @5 Find an object in a large capture
# Focus the Properties object selector and press Ctrl+Space.
# Try 'west relay output', then '#2040' for Relay west 2040, Reading 20400.
foreach ($sample in 1..2048) {
    $district = if ($sample % 2 -eq 0) { 'west' } else { 'east' }
    [pscustomobject]@{
        Name     = 'Relay {0} {1:0000}' -f $district, $sample
        District = $district
        Reading  = $sample * 10
    }
}
#endregion

#region @6 Inspect collections directly in Properties
# Result 1 has dictionary keys. Filter for 'dock-north' or go to
# $['North''s uplink'].Address. Result 2 has 58 indexed items; use Load more.
[ordered]@{
    "North's uplink" = [pscustomobject]@{ Address = 'dock-north'; Channel = 7 }
    'South spare' = 'dock-south'
}
,([int[]](1..58))
#endregion

#region @7 Drill into a later collection page
# Expand Items and choose Load more twice. Filter for station-43.
# Right-click that row, choose Inspect as Object, then use Back.
# The filter, the same station, and the already visited pages return.
$stations = [ordered]@{}
foreach ($number in 1..82) {
    $stations[('station-{0:D2}' -f $number)] = [pscustomobject]@{
        Relay = 'North pier {0:D2}' -f $number
        SignalDb = -25 - ($number % 37)
        Channel = (1 + ($number % 16))
        Status = if ($number % 7 -eq 0) { 'Review' } else { 'Ready' }
    }
}
$stations
#endregion

#region @8 Return from a nested object to its source output
# In Grouped Results, use the third output (the same relay also appears first).
# In Properties, right-click Endpoint and choose Inspect as Object.
# Use Show Source in Results from the Properties header menu to return to
# output 3 without closing the endpoint inspector. If a Ridge filter hides the
# relay, Show Source opens its row in Hierarchy and keeps the filter unchanged.
$harborRelay = [pscustomobject]@{
    Name = 'Harbor relay'
    Zone = 'Harbor'
    Endpoint = [pscustomobject]@{ Code = 'North Pier'; Channel = 12 }
}
$harborRelay
[pscustomobject]@{
    Name = 'Ridge beacon'
    Zone = 'Ridge'
    Endpoint = [pscustomobject]@{ Code = 'West Hill'; Channel = 7 }
}
$harborRelay
#endregion

#region @9 Edit and undo a direct stored property
# Select North Quay in Results Explorer. In Properties, edit Timeout to 25.
# Right-click Timeout (or Shift+F10), choose Undo Last Edit, and watch the
# result return to 5. The other output keeps its own value the whole time.
[pscustomobject]@{ Station = 'North Quay'; Timeout = 5; State = 'Ready' }
[pscustomobject]@{ Station = 'South Pier'; Timeout = 10; State = 'Standby' }
#endregion
