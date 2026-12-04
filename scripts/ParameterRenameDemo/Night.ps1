Import-Module "$PSScriptRoot/Relay.psm1"

$options = @{ 'Timeout' = 25; Station = 'Alder Yard' }
Get-RelayStatus @options
