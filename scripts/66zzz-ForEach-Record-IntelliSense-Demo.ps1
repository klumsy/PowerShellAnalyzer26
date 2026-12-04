# Before running, press Ctrl+Space after "Sig" in the last line of region 1.
# Region 2 works in the editor or when pasted into the command bar as a draft.

#region @1 Collect inspected relay readings
$samples = @(
    [pscustomobject]@{ Site = 'Alder Ridge'; Reading = @{ SignalDb = -42; NoiseFloor = -84 }; State = 'Ready' }
    [pscustomobject]@{ Site = 'North Pier'; Reading = @{ SignalDb = -53; RetryCount = 2 }; State = 'Ready' }
)
$report = @(foreach ($sample in $samples) {
    if ($sample.State -eq 'Skip') { continue }
    [pscustomobject]@{ 'Relay Station' = $sample.Site; Reading = $sample.Reading }
})
$report[1].Reading.SignalDb
#endregion

#region @2 Sort output from a bounded survey function
function Get-PsaSurveySample {
    foreach ($channel in 1..4) {
        if ($channel -eq 2) { continue }
        [pscustomobject]@{ Channel = $channel; SignalDb = -38 - $channel; Station = 'North Pier' }
    }
}
Get-PsaSurveySample | Sort-Object -Property SignalDb
#endregion
