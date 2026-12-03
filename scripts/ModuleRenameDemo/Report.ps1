# Before running: put the caret on Get-FieldPSARelayHealth and choose Search > Rename Symbol.
# Rename it to Read-PSARelayHealth and compare the script, module, and manifest edits.

#region @1 Relay health report
Import-Module "$PSScriptRoot/RelayHealth.psd1" -Prefix Field
RelayHealth\Get-FieldPSARelayHealth -Station 'North Ridge'
FieldRelayHealth -Station 'South Dock'
#endregion
