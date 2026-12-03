# Try Ctrl+Space inside 'North Lab' before running this region.
# Signature help uses the imported name. Alt+F12 opens the original function.

#region @1 Survey the North Lab with an explicit module prefix
Import-Module -Prefix 'Lab' -Name "$PSScriptRoot/SignalSurvey/SignalSurvey.psd1"
Get-LabPSASignal -Station 'North Lab' -Batch 8
#endregion
