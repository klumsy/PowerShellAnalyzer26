using module './RouteSurvey/RouteSurvey.psd1'

function Invoke-FieldCheckpoint {
    # Try Ctrl+Space after North, Ctrl+Shift+Space within the call,
    # or Alt+F12 on Get-PSASurveyCheckpoint before running the script.
    RouteSurveyCore\Get-PSASurveyCheckpoint -Station 'North Pier'
}

Invoke-FieldCheckpoint
