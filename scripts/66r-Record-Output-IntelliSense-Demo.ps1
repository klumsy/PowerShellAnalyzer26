# Open this file from the repository workspace in a fresh runspace.
# Before running it, press Ctrl+Space just after Wind in WindKnots.
# The fields come from the module's actual record, not from a .NET OutputType.
# Delete the property list (keep a space after -Property) to see every field.

#region @1 Inspect a sensor record through the pipeline
Import-Module -Name "$PSScriptRoot/SensorBriefing/SensorBriefing.psd1"
SensorBriefing\Get-PSARunwayTelemetry -Station 'North Pier' |
    Sort-Object -Property Station |
    Select-Object -Property Station, WindKnots, Status
#endregion
