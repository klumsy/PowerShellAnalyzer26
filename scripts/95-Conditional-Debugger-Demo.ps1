function Invoke-PSAFleetProbe {
    <#
    .SYNOPSIS
    Classifies one synthetic fleet request.

    .PARAMETER Request
    An object containing the service name, region, latency and incident tags.
    #>
    param(
        [Parameter(Mandatory)]
        [pscustomobject]$Request
    )

    $latency = $Request.LatencyMs
    # Set a conditional breakpoint on the next line:
    # $Request.Name -eq 'Gateway' -and $latency -ge 100
    $status = if ($latency -ge 100) { 'Investigate' } else { 'Healthy' }

    [pscustomobject]@{
        Name = $Request.Name
        Region = $Request.Region
        Status = $status
        LatencyMs = $latency
        Details = [ordered]@{
            Tags = $Request.Tags
            TargetMs = 100
            OverByMs = [Math]::Max(0, $latency - 100)
        }
    }
}

$requests = @(
    [pscustomobject]@{ Name = 'Accounts'; Region = 'West'; LatencyMs = 42; Tags = @('authentication') }
    [pscustomobject]@{ Name = 'Gateway'; Region = 'East'; LatencyMs = 85; Tags = @('edge') }
    [pscustomobject]@{ Name = 'Gateway'; Region = 'West'; LatencyMs = 146; Tags = @('edge', 'peak-hour') }
    [pscustomobject]@{ Name = 'Catalog'; Region = 'North'; LatencyMs = 67; Tags = @('search') }
)

foreach ($request in $requests) {
    Invoke-PSAFleetProbe -Request $request
}
