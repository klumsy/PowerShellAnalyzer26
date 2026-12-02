$rate = 7
$stamp = [DateTimeOffset]::new(2026, 12, 2, 12, 30, 0, [TimeSpan]::FromHours(-8))
$waitTime = [TimeSpan]::FromSeconds(45)
$stationId = [guid]'4f15e6bc-d44d-47a8-975a-ae07ca4d8511'
$utc = [DateTime]::new(2026, 12, 2, 12, 30, 0, [DateTimeKind]::Utc)
$readings = [int[]]@(5, 8, 13)
[ValidateRange(0, 10)]$bounded = 5
$rate # Breakpoint
$stamp
$waitTime
$stationId
$utc
$readings -join ','
