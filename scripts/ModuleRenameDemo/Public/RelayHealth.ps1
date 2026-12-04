function Get-PSARelayHealth {
    param([string] $Station)

    [pscustomobject]@{
        Station = $Station
        SignalDbm = -61
        Status = 'Nominal'
    }
}
