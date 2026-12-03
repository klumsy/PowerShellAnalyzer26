function Get-PSARunwayTelemetry {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [ValidateSet('North Pier', 'North Ridge', 'Harbor Gate')]
        [string] $Station
    )

    [pscustomobject]@{
        Station   = $Station
        WindKnots = 14
        Status    = 'Ready'
    }
}

function Get-PSARunwayInternalNote { 'Only for the Runway module' }

Set-Alias psaRunway Get-PSARunwayTelemetry
Export-ModuleMember -Function Get-PSARunway* -Alias psaRunway
