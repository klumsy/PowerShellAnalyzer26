# Press F1 on Get-RelaySummary or -Area in the last line, before running this script.

#region @1 Inspect a relay snapshot
function Get-RelaySummary {
    <#
    .SYNOPSIS
    Summarizes an observation from the relay network.

    .DESCRIPTION
    Returns the relay, region, and signal level as one object for further inspection.

    .PARAMETER Region
    Selects the region shown in the report. Area is an alias for this parameter.

    .EXAMPLE
    PS> Get-RelaySummary -Region West

    Reads the West relay observation. Inspect the returned object in Results Explorer.

    .EXAMPLE
    Get-RelaySummary -Area East |
        Select-Object Station, Signal

    Projects the station and signal for the East relay.

    .OUTPUTS
    System.Management.Automation.PSCustomObject

    .LINK
    about_Comment_Based_Help
    #>
    [CmdletBinding()]
    param([Alias('Area')][ValidateSet('West', 'East')][string] $Region = 'West')

    [pscustomobject]@{ Station = 'Signal Pier'; Region = $Region; Signal = 53 }
}

Get-RelaySummary -Area West
#endregion
