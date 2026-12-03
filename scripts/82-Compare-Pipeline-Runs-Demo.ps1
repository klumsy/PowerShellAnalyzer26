# Run Ctrl+1, then Ctrl+2, in the same runspace.
# Open Run > Output History > Compare Runs. Change Match by to StationId.
# Harbor moved but did not change. Ridge changed, Orchard is new, and Dunes is gone.
#
# For an offline comparison, run @3 and save a Results Snapshot from File.
# Run @4 and save another. Open the first snapshot, click Compare With,
# choose the second file, and match by StationId. Inspect Ridge's samples.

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
[pscustomobject]@{ StationId = 'Ridge'; Survey = [ordered]@{ Readings = @(18, 24); State = 'Scheduled' } }
[pscustomobject]@{ StationId = 'Harbor'; Survey = [ordered]@{ Readings = @(20); State = 'Ready' } }
[pscustomobject]@{ StationId = 'Retired'; Survey = [ordered]@{ Readings = @(7); State = 'Closed' } }
#endregion

#region @4 Current nested survey
[pscustomobject]@{ StationId = 'Harbor'; Survey = [ordered]@{ State = 'Ready'; Readings = @(20) } }
[pscustomobject]@{ StationId = 'Ridge'; Survey = [ordered]@{ Readings = @(18, 31); State = 'Ready' } }
[pscustomobject]@{ StationId = 'Orchard'; Survey = [ordered]@{ Readings = @(9); State = 'New' } }
#endregion
