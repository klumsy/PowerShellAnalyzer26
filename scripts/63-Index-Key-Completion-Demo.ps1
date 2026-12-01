# In the editor, press Ctrl+1 to load the dictionary in the active runspace.
# On the lookup line, select ['North station' but leave the closing ]. Type [ to see the keys.
# Choose O'Brien dock and press Tab. The editor escapes the apostrophe and leaves the closing ].
# Press Ctrl+2 to inspect that station. You can also type $stationMap[ in the command bar.
# In @3, do the same after the ?. PowerShell needs the braces for a null-conditional index.

#region @1 Load station data
$stationMap = [ordered]@{
    'North station' = [pscustomobject]@{ Region = 'West'; State = 'Online'; LatencyMs = 42 }
    "O'Brien dock" = [pscustomobject]@{ Region = 'South'; State = 'Degraded'; LatencyMs = 137 }
    'Summit relay' = [pscustomobject]@{ Region = 'East'; State = 'Online'; LatencyMs = 28 }
}
#endregion

#region @2 Inspect a station
$stationMap['North station'] # leave this comment and the closing bracket
#endregion

#region @3 Inspect a station only if the map exists
${stationMap}?['North station'] # keep the ?, closing bracket, and comment
#endregion
