# Delete "nalDb" from the filter and press Ctrl+Space, then Tab. SignalDb is
# shared by both switch branches. TemperatureC and HumidityPercent are not.
# Ctrl+1 runs the whole region and returns the station above the threshold.

#region @1 Filter readings from a switch
function Get-PSADemoSwitchSurvey {
    param([string[]]$Bands)
    switch -Wildcard ($Bands) {
        'Ignore*' { continue }
        'Ridge*' {
            [pscustomobject]@{
                Station = 'Ridge West'
                Survey = @{ Readings = @([pscustomobject]@{ SignalDb = 42; TemperatureC = 8 }) }
            }
            break
        }
        default {
            [pscustomobject]@{
                Station = 'Alder Harbor'
                Survey = @{ Readings = @([pscustomobject]@{ SignalDb = 19; HumidityPercent = 72 }) }
            }
        }
    }
}

Get-PSADemoSwitchSurvey -Bands Ignore,Harbor,Ridge |
    Where-Object { $_.Survey.Readings[0].SignalDb -ge 30 }
#endregion
