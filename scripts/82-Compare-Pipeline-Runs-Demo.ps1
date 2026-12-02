# Run Ctrl+1, then Ctrl+2, in the same runspace.
# Open Run > Output History > Compare Runs. Change Match by to StationId.
# Harbor moved but did not change. Ridge changed, Orchard is new, and Dunes is gone.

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
