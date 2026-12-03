#region @1 Enrich a relay reading in place
$relay = [pscustomobject]@{ Station = 'Alder Dock' }
$relay | Add-Member -NotePropertyMembers @{
    State = 'Nominal'
    Signal = [pscustomobject]@{
        'Signal Strength' = -38
        Channel = 12
    }
}

# Before running: type Sig after the final dot, then press Ctrl+Space and Tab.
$relay.Signal.'Signal Strength' # Stored note value, no getter
#endregion

#region @2 Enrich imported JSON rows in the pipeline
$report = '[{"Station":"Alder Dock"},{"Station":"Briar Wharf"}]' |
    ConvertFrom-Json |
    Sort-Object Station |
    Add-Member -NotePropertyName 'Survey Status' -NotePropertyValue 'Checked' -PassThru
$report | Select-Object Station, 'Survey Status'
#endregion
