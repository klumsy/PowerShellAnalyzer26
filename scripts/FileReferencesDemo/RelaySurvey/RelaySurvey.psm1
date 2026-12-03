function Get-PSARelayReading {
    param([string] $Station)

    [pscustomobject]@{
        Station = $Station
        SignalDbm = -57
        Status = 'Nominal'
        Diagnostics = [ordered]@{ Channel = 12; Retries = 0 }
    }
}

Export-ModuleMember -Function Get-PSARelayReading
