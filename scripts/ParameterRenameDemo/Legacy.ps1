Import-Module "$PSScriptRoot/Relay.psm1"

# Declared aliases stay valid after renaming the canonical parameter.
Get-RelayStatus -Delay 17 -Station 'Old Wharf'
