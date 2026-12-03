# Open the repository as a workspace, then open this script before running it.
# Change Extension to ExtTypo, place the caret after Ext, then press Ctrl+Space.
# The candidate comes from Read-ReportFile.ps1, even if that file is not open.

& "$PSScriptRoot/CompanionOutput/Read-ReportFile.ps1" | Select-Object -Property Name,Extension

# To complete a member instead, replace the pipeline above with these two lines:
# $report = & "$PSScriptRoot/CompanionOutput/Read-ReportFile.ps1"
# $report.LastWriteTime
