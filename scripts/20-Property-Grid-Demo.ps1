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
