# Exported by the recursive loader in Measurements.psm1.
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
        SignalDb = (Get-PSASignalLoss -Batch $Batch)
    }
}
