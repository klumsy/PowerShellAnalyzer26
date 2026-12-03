# In a fresh runspace, put the caret after Sig in 'Signal Strength' and press Ctrl+Space.

#region @1 Preserve a nested record under a new name
function Get-HarborReading {
    [pscustomobject]@{
        Station = 'Alder Point'
        Link = [pscustomobject]@{ 'Signal Strength' = -38; Band = 'VHF' }
        Samples = @(
            [pscustomobject]@{ Channel = 12; Reading = 31; Unit = 'dB' }
            [pscustomobject]@{ Channel = 14; Reading = 42; Unit = 'dB' }
        )
    }
}

$view = Get-HarborReading | Select-Object Station, @{ Name = 'Stats'; Expression = { $_.Link } }
$view.Stats.'Signal Strength'
$view
#endregion

#region @2 Expand the recorded samples into individual rows
Get-HarborReading | Select-Object -ExpandProperty Samples | Select-Object Channel, Reading, Unit
#endregion
