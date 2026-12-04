#region @1 Complete a fallback reading before running the draft
$sample = 'offline'
$report = try {
    $signal = [int]$sample
    [pscustomobject]@{ Station = 'North Ridge'; Reading = @{ SignalDb = $signal; Raw = $sample } }
}
catch {
    [pscustomobject]@{ Station = 'North Ridge'; Reading = @{ SignalDb = -90; Recovered = $true } }
}
finally {
    $sample = $null
}

# Ctrl+Space after .Reading. offers SignalDb in both paths.
$report.Reading.SignalDb
#endregion

#region @2 Output before a fault and output from finally are still separate rows
function Get-PSARecoveryLog {
    try {
        [pscustomobject]@{ Stage = 'Probe'; Reading = @{ SignalDb = -61 } }
        throw 'Remote reading was interrupted'
    }
    catch {
        [pscustomobject]@{ Stage = 'Fallback'; Reading = @{ SignalDb = -90 } }
    }
    finally {
        [pscustomobject]@{ Stage = 'Cleanup'; Reading = @{ SignalDb = 0 } }
    }
}

# Complete SignalDb in the latest possible row, or where each row enters a filter.
$log = Get-PSARecoveryLog
$log[2].Reading.SignalDb
$log | Where-Object { $_.Reading.SignalDb -le 0 }
#endregion
