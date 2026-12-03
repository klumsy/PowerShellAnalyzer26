# In a fresh runspace, place the caret after Sig on the last line and press Ctrl+Space.
# Both branches return a record with Survey.Metrics[0].SignalDb. Neither branch runs during completion.

#region @1 Complete a conditional relay reading
function Get-PSADemoRelayReading {
    param([string]$Site)

    if ($Site -eq 'North Ridge') {
        return [pscustomobject]@{
            Site = $Site
            Survey = @{ Metrics = @([pscustomobject]@{ SignalDb = 42; TemperatureC = 8 }) }
        }
    } elseif (-not $Site) {
        return
    }

    [pscustomobject]@{
        Site = $Site
        Survey = @{ Metrics = @([pscustomobject]@{ SignalDb = 19; HumidityPercent = 72 }) }
    }
}

$reading = Get-PSADemoRelayReading -Site 'North Harbor'
$reading.Survey.Metrics[0].SignalDb
#endregion
