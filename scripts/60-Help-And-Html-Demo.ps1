#region @1 Render help as HTML
Get-HelpAsHtml Get-Process
#endregion

#region @2 Register native help with an example and related command
function Get-PSADemoRelayStatus {
    <#
    .SYNOPSIS
    Reports the sample relay state.
    .DESCRIPTION
    Returns a small typed record representing an example relay in a station survey.
    .PARAMETER Station
    Display name of the relay station.
    .EXAMPLE
    Get-PSADemoRelayStatus -Station 'North Pier' |
        Select-Object Station, State

    Shows the station and its reported state.
    .LINK
    Get-PSADemoRelayInventory
    #>
    param([string] $Station = 'North Pier')
    [pscustomobject]@{ Station = $Station; State = 'Ready'; Sectors = 3 }
}

function Get-PSADemoRelayInventory {
    <#
    .SYNOPSIS
    Lists the demo relay stations.
    .LINK
    Get-PSADemoRelayStatus
    #>
    'North Pier', 'Harbor East'
}

# Enter Get-PSADemoRelayStatus in the Help tab after running this region.
# Jump to Examples, open the code as a draft, or follow the Related Links.
#endregion
