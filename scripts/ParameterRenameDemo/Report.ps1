Import-Module "$PSScriptRoot/Relay.psm1"

# Use Rename Parameter here to preview the full workspace edit before running.
Relay\Get-RelayStatus -Timeout:12 -Station 'North Pier'
