# Set an F9 breakpoint on the marked line and press F5.
# In Locals, choose a variable, then View Value > Set Value.
$station = 'Harbor'
$retryCount = 2
$retryDelay = [TimeSpan]::FromSeconds(45)
$startedAt = [DateTimeOffset]::new(2026, 12, 2, 12, 30, 0, [TimeSpan]::FromHours(-8))

$null = $retryCount # Breakpoint: try editing retryCount to 4 or retryDelay to 00:01:30.

[pscustomobject]@{
    Station      = $station
    RetryCount   = $retryCount
    RetrySeconds = $retryDelay.TotalSeconds
    StartedAt    = $startedAt.ToString('o')
}
