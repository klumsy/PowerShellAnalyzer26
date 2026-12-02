# Open the repository as the workspace. Before running this script, put
# the caret after Ext in Extension below and press Ctrl+Space.
Import-Module -Name "$PSScriptRoot/DeclaredOutput/ScriptFiles.psm1"
Get-PsaExampleScript | Select-Object -Property Name,Extension

# To try member completion instead, replace the pipeline above with:
# $sample = Get-PsaExampleScript
# $sample.LastWriteTime
# Place the caret after Last and press Ctrl+Space.
