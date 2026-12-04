$script:ReadingExports = @('Get-PSARelayMeasurement')

function Get-PSARelayMeasurement {
    [CmdletBinding()]
    param(
        [ValidateSet('North Lab', 'North Ridge', 'South Tower')]
        [string] $Station,
        [int] $Batch = 1
    )

    [pscustomobject]@{
        Station = $Station
        Batch = $Batch
        SignalDb = -51 + $Batch
    }
}
