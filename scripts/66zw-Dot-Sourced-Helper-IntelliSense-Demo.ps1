# Open the repository as a workspace. Before running this script, try Ctrl+Space
# on the North prefix, Ctrl+Shift+Space for the signature, or Alt+F12 on the command.

#region @1 Relay checkpoint
$helperPath = Join-Path $PSScriptRoot 'RelayHelperDemo/Load-RelayTools.ps1'
. $helperPath

Get-DemoRelayCheckpoint -Station 'North Pier' # Keep this comment when accepting completion.
#endregion
