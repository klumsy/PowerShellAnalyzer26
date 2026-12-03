#region @1 Inspect the latest dock reading
Import-Module "$PSScriptRoot/RelaySurvey/RelaySurvey.psm1" -Force
Get-PSARelayReading -Station 'Alder Dock'
#endregion
