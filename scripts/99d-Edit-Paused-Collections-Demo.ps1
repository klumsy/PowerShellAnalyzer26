# Set a breakpoint on the marked line and press F5. In Locals, select
# readings, route, or dispatch. Choose View Value > Edit Items.
function Invoke-RelayDispatch {
    $readings = [int[]]@(12, 17, 21)
    $originalReadings = $readings
    $route = [ordered]@{ Station = 'Harbor'; Retry = 3; Ready = $false }
    $originalRoute = $route
    $dispatch = @('review', 7, $true)

    $null = $readings # Breakpoint: try Watch $readings[0] before applying an edit.

    [pscustomobject]@{
        Readings         = $readings -join ', '
        OriginalReadings = $originalReadings -join ', '
        Station          = $route.Station
        Retry            = $route.Retry
        OriginalRetry    = $originalRoute.Retry
        Ready            = $route.Ready
        Dispatch         = $dispatch -join ', '
    }
}

Invoke-RelayDispatch
