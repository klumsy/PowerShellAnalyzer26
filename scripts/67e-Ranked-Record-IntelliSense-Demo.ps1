# Ctrl+Space after Antenna. offers the strongest relay's actual fields.
# Nothing runs until you explicitly execute the region.
#region @1 Strongest relay
$relays = @(
    [pscustomobject]@{ Station = 'North pier'; Rank = 38; Sequence = 1; Battery = 81 }
    [pscustomobject]@{ Station = 'East pier';  Rank = 62; Sequence = 2; Uptime = 96 }
    [pscustomobject]@{
        Station = 'South pier'; Rank = 62; Sequence = 3
        Antenna = @{ 'Signal dB' = 53; Band = 'VHF' }
    }
)

$strongest = @($relays | Sort-Object Rank,Sequence -Descending -Top 1)
$strongest[0].Antenna.'Signal dB' # 53
#endregion

#region @2 First stable tie
# Stable keeps the earlier input first when the Rank fields are equal.
$routes = @(
    [pscustomobject]@{ Rank = 10; PrimaryChannel = 14 }
    [pscustomobject]@{ Rank = 10; BackupChannel = 22 }
)
($routes | Sort-Object Rank -Stable | Select-Object -First 1).PrimaryChannel # 14
#endregion
