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
        $snapshot = [pscustomobject]@{
            Station = $station
            Sample  = $sample
            Metrics = [ordered]@{ Signal = $signal; Threshold = $threshold; State = $state }
            Bands   = @(25, $signal, 92)
        }
        Add-Member -InputObject $snapshot -MemberType ScriptProperty -Name LiveProbe -Value {
            throw 'A passive debugger snapshot should never run this getter.'
        }
        '{0:000} | {1,-12} | signal {2:00} | {3}' -f $sample, $station, $signal, $state
        Start-Sleep -Milliseconds 500
    }
}

function Start-PSARelaySurvey {
    param([int] $Count)
    $snapshot = [ordered]@{ Station = 'Survey control'; Plan = @{ Samples = $Count; IntervalMs = 500 } }
    Invoke-PSARelaySweep -Count $Count
}

Write-Host "PSA26 attach demo: choose pwsh ($PID) in Debug > Local Runspaces."
Start-PSARelaySurvey -Count $Samples
Write-Host 'Sweep complete.'
