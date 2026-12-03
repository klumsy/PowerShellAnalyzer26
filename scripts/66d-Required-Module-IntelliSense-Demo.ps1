Import-Module -Name (Join-Path $PSScriptRoot 'RouteSurvey/RouteSurvey.psd1')

# Before running: press Ctrl+Space after North inside the quotes.
# Ctrl+Shift+Space shows the signature; Alt+F12 on the command opens Core's source.
RouteSurveyCore\Get-PSASurveyCheckpoint -Station 'North Pier'
