#region @1 Inspect the latest dock reading
$modulePath = Join-Path $PSScriptRoot 'RelaySurvey/RelaySurvey.psm1'
Import-Module $modulePath -Force
Get-PSARelayReading -Station 'Alder Dock'
#endregion
