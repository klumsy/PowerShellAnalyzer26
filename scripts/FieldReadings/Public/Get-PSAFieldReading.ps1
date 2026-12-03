function Get-PSAFieldReading {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [ValidateSet('North Ridge', 'Harbor Lab', 'Cedar Point')]
        [string] $Station,

        [ValidateRange(1, 100)]
        [int] $Samples = 8
    )

    [pscustomobject]@{
        Station = $Station
        Samples = $Samples
        CorrectedReading = (Get-PSAFieldCalibration) * $Samples
    }
}
