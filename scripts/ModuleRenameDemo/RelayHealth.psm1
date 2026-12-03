function Get-PSARelayHealth {
    param([string] $Station)

    [pscustomobject]@{
        Station = $Station
        SignalDbm = -61
        Status = 'Nominal'
    }
}

Set-Alias RelayHealth 'Get-PSARelayHealth'
Export-ModuleMember -Function 'Get-PSARelayHealth' -Alias 'RelayHealth'
