#region @1 Load a command with its own local help
function global:Get-PSADemoStationInventory {
    <#
    .SYNOPSIS
    Lists the current inventory for the requested region.

    .DESCRIPTION
    Emits synthetic station records with a name, online count, and nested sensor names.

    .PARAMETER Region
    The region to include in the station records.

    .EXAMPLE
    Get-PSADemoStationInventory -Region 'North Gate'
    #>
    [CmdletBinding()]
    param([string] $Region = 'North Gate')

    [pscustomobject]@{
        Station = 'North Beacon'
        Region  = $Region
        Online  = 3
        Sensors = @('Wind', 'Temperature', 'Pressure')
    }

    [pscustomobject]@{
        Station = 'Harbor Relay'
        Region  = $Region
        Online  = 2
        Sensors = @('Humidity', 'Visibility')
    }
}
#endregion

#region @2 Hover over the command, press F1, or run it
Get-PSADemoStationInventory -Region 'North Gate'
#endregion
