#region @1 Filesystem
Get-ChildItem -Path $PSScriptRoot |
    Select-Object Name, Length, LastWriteTime, Extension, FullName
#endregion

#region @2 Stored survey record
# Inspect Stored Value on PSADemoRelaySurvey under Variable: in Provider Explorer.
$global:PSADemoRelaySurvey = [pscustomobject]@{
    Station = 'North Ridge'
    Ready   = $true
    Survey  = [ordered]@{
        Route    = 'Coastal Relay'
        Readings = @(18, 24, 37)
    }
}
#endregion

#region @3 Definitions
# Inspect Definition on Get-PSADemoRelaySummary under Function:, or psarelaydemo under Alias:.
function global:Get-PSADemoRelaySummary {
    [pscustomobject]@{ Station = 'North Ridge'; State = 'Ready'; Readings = @(18, 24, 37) }
}
Set-Alias -Scope Global -Name psarelaydemo -Value Get-PSADemoRelaySummary
#endregion

#region @4 Named drive address
# Refresh Providers, press Ctrl/Cmd+L, and enter the address below.
# The Provider tree opens the named drive and just the folders that lead to this file.
if (-not (Get-PSDrive -Name PsaProviderAddressDemo -ErrorAction SilentlyContinue)) {
    New-PSDrive -Name PsaProviderAddressDemo -PSProvider FileSystem -Root $PSScriptRoot -Scope Global | Out-Null
}
'PsaProviderAddressDemo:/RouteSurvey/Core/RouteSurveyCore.psm1'
#endregion
