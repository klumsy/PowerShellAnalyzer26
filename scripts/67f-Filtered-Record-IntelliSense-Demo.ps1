# Before running, put the caret after Sig in the final line and press Ctrl+Space.
# Tab completes the property from rows that can pass the literal filter.
# Run region @1 to see the primary link's signal reading.

#region @1 Filter a mixed survey
$readings = @(
    [pscustomobject]@{
        Kind = 'Link'
        Station = 'North Pier'
        Tier = 2
        Packet = [pscustomobject]@{ 'Signal dB' = -55; Channel = 'UHF-04' }
    }
    [pscustomobject]@{
        Kind = 'Link'
        Station = 'East Ridge'
        Tier = 4
        Packet = [pscustomobject]@{ 'Signal dB' = -62; Channel = 'UHF-07' }
    }
    [pscustomobject]@{
        Kind = 'Battery'
        Station = 'Harbor'
        Tier = 3
        Packet = [pscustomobject]@{ Voltage = 48; ReserveMinutes = 90 }
    }
)

$primary = $readings | Where-Object { $_.Kind -eq 'Link' -and $_.Tier -le 2 }
$primary.Packet.'Signal dB'
#endregion
