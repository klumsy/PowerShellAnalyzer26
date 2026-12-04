Import-Module (Join-Path $PSScriptRoot 'RouteSurvey/RouteSurvey.psd1')

function Get-FieldCheckpoint {
    # Before running, try Ctrl+Space after North, Ctrl+Shift+Space inside
    # the call, or Alt+F12 on the command name to open the dependency.
    RouteSurveyCore\Get-PSASurveyCheckpoint -Station 'North Pier'
}

Get-FieldCheckpoint
