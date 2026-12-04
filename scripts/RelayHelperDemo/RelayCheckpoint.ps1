function Get-DemoRelayCheckpoint {
    param([ValidateSet('North Pier', 'South Pier', 'West Battery')][string]$Station)

    [pscustomobject]@{
        Station = $Station
        State = 'Ready'
        SignalDb = -43
    }
}
