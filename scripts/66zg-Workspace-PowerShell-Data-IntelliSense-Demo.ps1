# With this saved file open in the workspace, press Ctrl+Space after Rel on the last line.
#region @1 Relay settings from a PowerShell data file
$relay = Import-PowerShellDataFile -LiteralPath "$PSScriptRoot/DeploymentData/relay.psd1"
$relay.Deployment['Relay Station']
#endregion
