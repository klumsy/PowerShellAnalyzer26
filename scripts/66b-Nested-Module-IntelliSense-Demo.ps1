using module './SignalSurvey/SignalSurvey.psd1'

# Before running, try Ctrl+Space after "North" in the Station value.
# Ctrl+Shift+Space shows the parameter; Alt+F12 on the command opens its .ps1 source.
SignalSurvey\Get-PSASignalReading -Station 'North Lab' -Batch 8
SignalSurvey\Get-PSASurveySummary -Site 'Ridge survey'
