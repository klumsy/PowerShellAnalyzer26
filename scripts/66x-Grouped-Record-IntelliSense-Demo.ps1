# Before running, put the caret after Rel in 'Relay Station' and press Ctrl+Space.
# Completion follows each group's original records, including the nested Link object.

#region @1 Group coastal and harbor relays
function Get-CoastalSurveyRelay {
    [pscustomobject]@{
        Zone = 'Coastal'; 'Relay Station' = 'Beacon'; Link = [pscustomobject]@{ SignalDb = -38; Channel = 12 }
    }
    [pscustomobject]@{
        Zone = 'Coastal'; 'Relay Station' = 'Alder'; Link = [pscustomobject]@{ SignalDb = -42; Channel = 14 }
    }
    [pscustomobject]@{
        Zone = 'Harbor'; 'Relay Station' = 'Pier'; Link = [pscustomobject]@{ SignalDb = -53; Channel = 18 }
    }
}

$surveyGroups = Get-CoastalSurveyRelay | Group-Object -Property Zone
$surveyGroups[0].Group[0].'Relay Station'
$surveyGroups[0].Group[0].Link.SignalDb
#endregion

#region @2 Return the original records to Results Explorer
$surveyGroups | Select-Object -ExpandProperty Group |
    Select-Object -Property 'Relay Station', Zone, Link
#endregion
