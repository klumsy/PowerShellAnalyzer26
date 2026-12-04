$modulePath = Join-Path $PSScriptRoot 'RouteSurvey/RouteSurvey.psd1'
Import-Module -Name $modulePath

function Get-FieldCheckpoint {
    # Before running: Ctrl+Space inside the station value, Ctrl+Shift+Space for
    # parameter sets, or Alt+F12 on the command to open its defining file.
    RouteSurveyCore\Get-PSASurveyCheckpoint -Station 'North Pier'
}

Get-FieldCheckpoint
