# Run Ctrl+1, then Ctrl+2, in the same runspace.
# Open Run > Output History > Compare Runs. Change Match by to StationId.
# Harbor moved but did not change. Ridge changed, Orchard is new, and Dunes is gone.
# Choose Removed in the state picker to isolate Dunes. Back in Any state,
# press Ctrl/Cmd+F and search for Reading or Standby. Enter selects a match.
#
# For a saved baseline, run @3 and choose File > Save Results Snapshot.
# Run @4, then choose File > Compare Results with Saved Baseline and pick
# the @3 file. Match by StationId and inspect Ridge's samples. You can also
# open the baseline and choose Compare Current. Neither path needs a second file.
# Find Readings to jump to the changed sample. Ridge also gains Channel and
# loses LegacyBand. The live Calibration object is unavailable in snapshots,
# but it does not hide changes in the fully captured Survey collection.
# For an offscreen match, run @5 and @6, match by StationId, and find
# "Validate antenna". The two matches are near the end of the capture.

#region @1 Baseline sensor inventory
[pscustomobject]@{ StationId = 'Ridge';   Reading = 42; Status = 'Ready';   Area = 'North' }
[pscustomobject]@{ StationId = 'Harbor';  Reading = 18; Status = 'Ready';   Area = 'Coast' }
[pscustomobject]@{ StationId = 'Dunes';   Reading =  7; Status = 'Standby'; Area = 'South' }
#endregion

#region @2 Current sensor inventory
[pscustomobject]@{ StationId = 'Harbor';  Reading = 18; Status = 'Ready';   Area = 'Coast' }
[pscustomobject]@{ StationId = 'Ridge';   Reading = 46; Status = 'Ready';   Area = 'North' }
[pscustomobject]@{ StationId = 'Orchard'; Reading = 24; Status = 'New';     Area = 'East' }
#endregion

#region @3 Baseline nested survey
[pscustomobject]@{
    StationId = 'Ridge'
    Survey = [ordered]@{ Readings = @(18, 24); State = 'Scheduled'; LegacyBand = 'VHF' }
    Calibration = [object]::new()
}
[pscustomobject]@{ StationId = 'Harbor'; Survey = [ordered]@{ Readings = @(20); State = 'Ready' } }
[pscustomobject]@{ StationId = 'Retired'; Survey = [ordered]@{ Readings = @(7); State = 'Closed' } }
#endregion

#region @4 Current nested survey
[pscustomobject]@{ StationId = 'Harbor'; Survey = [ordered]@{ State = 'Ready'; Readings = @(20) } }
[pscustomobject]@{
    StationId = 'Ridge'
    Survey = [ordered]@{ State = 'Ready'; Readings = @(18, 31); Channel = 'UHF-04' }
    Calibration = [object]::new()
}
[pscustomobject]@{ StationId = 'Orchard'; Survey = [ordered]@{ Readings = @(9); State = 'New' } }
#endregion

#region @5 Baseline antenna inventory
1..80 | ForEach-Object {
    [pscustomobject]@{ StationId = ('Relay {0:000}' -f $_); Reading = $_; Outcome = 'Scheduled' }
}
[pscustomobject]@{ StationId = 'Retired'; Reading = 5; Outcome = 'Uninstalled' }
#endregion

#region @6 Current antenna inventory
1..80 | ForEach-Object {
    [pscustomobject]@{
        StationId = 'Relay {0:000}' -f $_
        Reading = $_ + 1
        Outcome = if ($_ -in 72, 76) { 'Validate antenna' } else { 'Verified' }
    }
}
#endregion
