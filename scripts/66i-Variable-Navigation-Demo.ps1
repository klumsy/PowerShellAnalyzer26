# Try Alt+F12 and Shift+F12 on a read, a write, or @options.
#region @1 Build a route report
function Get-RouteReport {
    param([string] $Zone = 'North')

    $options = @{
        Culture = 'en-US'
    }
    $format = [System.Globalization.CultureInfo]::GetCultureInfo($options.Culture)
    $options = @{ InputObject = "Route: $Zone" }
    $label = Write-Output @options

    $routeCount = 2
    if ($Zone -eq 'North') {
        $routeCount += 3
    }

    [pscustomobject] @{
        Route   = $label
        Stops   = $routeCount.ToString($format)
        Culture = $format.Name
    }
}

Get-RouteReport
#endregion

#region @2 This is a different local variable
function Get-DepotCount {
    $routeCount = 12
    "Depot routes: $routeCount"
}

Get-DepotCount
#endregion
