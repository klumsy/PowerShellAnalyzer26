# In a fresh runspace, open this script and press Ctrl+Space after Signal.
# IntelliSense reads the producer's literal records without running or loading them.

#region @1 Describe a relay survey
function Get-PSADemoNestedSurvey {
    [pscustomobject]@{
        Station = 'North Ridge'
        Survey  = [ordered]@{
            'Relay status' = [pscustomobject]@{ FirmwareVersion = '2.8'; Ready = $true }
            Readings       = @(
                [pscustomobject]@{ SignalDb = 42; 'Noise floor' = 10 },
                [pscustomobject]@{ SignalDb = 39; 'Noise floor' = 11 }
            )
        }
    }
}

$survey = Get-PSADemoNestedSurvey
$survey.Survey.Readings[0].SignalDb
# For the map-key route, replace the line above with:
# $survey.Survey['Relay status'].FirmwareVersion
#endregion
