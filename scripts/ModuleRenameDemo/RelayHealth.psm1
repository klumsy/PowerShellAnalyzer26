. (Join-Path $PSScriptRoot 'Public/RelayHealth.ps1')
Set-Alias RelayHealth 'Get-PSARelayHealth'
Export-ModuleMember -Function 'Get-PSARelayHealth' -Alias 'RelayHealth'
