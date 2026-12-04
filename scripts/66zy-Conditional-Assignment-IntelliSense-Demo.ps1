#region @1 Conditional assignment
$band = 'Ridge'
$report = if ($band -eq 'Ridge') {
    [pscustomobject]@{
        Station = 'Alder Ridge'
        Survey = @{ SignalDb = 42; TemperatureC = 8 }
    }
} else {
    [pscustomobject]@{
        Station = 'Harbor West'
        Survey = @{ SignalDb = 19; HumidityPercent = 72 }
    }
}

# In a fresh runspace, press Ctrl+Space after Sig, then Tab. Both branches have SignalDb.
$report.Survey.SignalDb
#endregion
