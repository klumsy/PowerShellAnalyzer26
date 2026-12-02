function Get-PSASignalReading {
    [CmdletBinding()]
    param(
        [ValidateSet('North Lab', 'North Ridge', 'South Landing')]
        [string] $Station,
        [int] $Batch = 1
    )

    [pscustomobject]@{
        Station = $Station
        Batch = $Batch
        SignalDb = -42 - ($Batch % 7)
    }
}

Set-Alias Get-PSASignal Get-PSASignalReading
Export-ModuleMember -Function Get-PSASignalReading -Alias Get-PSASignal
