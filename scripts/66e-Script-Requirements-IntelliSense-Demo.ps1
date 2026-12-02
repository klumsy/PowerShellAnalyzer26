# Run this from the repository root, including when using the workbench.
# Unlike using module, a relative #requires path starts at the runspace location.
#Requires -Modules './scripts/RouteSurvey/RouteSurvey.psd1'

# Before running: Ctrl+Space after North, Ctrl+Shift+Space for the signature,
# or Alt+F12 on the command to open the dependency's declaration.
RouteSurveyCore\Get-PSASurveyCheckpoint -Station 'North Pier'
