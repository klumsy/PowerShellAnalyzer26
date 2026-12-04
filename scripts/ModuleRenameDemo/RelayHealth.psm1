. (Join-Path $PSScriptRoot 'Public/RelayHealth.ps1')
. "$PSScriptRoot/PublicExports.ps1"
Set-Alias RelayHealth 'Get-PSARelayHealth'
$script:PublicFunctions | Export-ModuleMember -Alias 'RelayHealth'
