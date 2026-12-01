param(
    [ValidateRange(1, 600)]
    [int] $Samples = 150
)

function Invoke-PSARelaySweep {
    param([int] $Count)

    $station = 'North relay'
    $threshold = 72
    for ($sample = 1; $sample -le $Count; $sample++) {
        $signal = 25 + ($sample * 17 % 68)
        $state = if ($signal -ge $threshold) { 'Ready' } else { 'Checking' }
        '{0:000} | {1,-12} | signal {2:00} | {3}' -f $sample, $station, $signal, $state
        Start-Sleep -Milliseconds 500
    }
}

Write-Host "PSA26 attach demo: choose pwsh ($PID) in Debug > Local Runspaces."
Invoke-PSARelaySweep -Count $Samples
Write-Host 'Sweep complete.'
