# Open the repository as a workspace. Before running this file, try:
# Ctrl+Space after North in the quoted value, Ctrl+Shift+Space for the
# signature, or Alt+F12 on Get-PSARunwayTelemetry to open the child source.
# The parent manifest pins the local Runway manifest's version and GUID.

#region @1 Consult telemetry exported by a nested manifest
Import-Module -Name "$PSScriptRoot/SensorBriefing/SensorBriefing.psd1"
SensorBriefing\Get-PSARunwayTelemetry -Station 'North Pier'
#endregion
