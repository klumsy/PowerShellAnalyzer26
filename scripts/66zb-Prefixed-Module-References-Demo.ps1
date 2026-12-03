# Put the caret on Get-FieldPSASignalReading and press Shift+F12 before running.
# The workspace results include the original declaration and the Lab alias in the other prefix demo.

#region @2 Survey the North Ridge through a qualified prefixed command
Import-Module -Prefix 'Field' -Name "$PSScriptRoot/SignalSurvey/SignalSurvey.psd1"
SignalSurvey\Get-FieldPSASignalReading -Station 'North Ridge' -Batch 3
#endregion
