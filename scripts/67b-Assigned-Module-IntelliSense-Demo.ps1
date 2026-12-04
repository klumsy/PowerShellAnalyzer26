using module './SignalSurvey/SignalSurvey.psd1'

# Before running, try Ctrl+Space after "North" in the Station value.
# Ctrl+Shift+Space shows the parameter. Alt+F12 opens the defining .ps1.
# Ctrl+- returns here. The array wrapper and the rest of the line stay in place.
$readings = @(SignalSurvey\Get-PSASignalReading -Station 'North Lab' -Batch 8)

$readings | Select-Object Station, Batch, SignalDb
