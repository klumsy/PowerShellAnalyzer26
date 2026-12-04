@{
    RootModule = 'RelayExportLists.psm1'
    ModuleVersion = '1.0.0'
    FunctionsToExport = @('Get-PSARelayMeasurement', 'Get-PSARelaySchedule')
    AliasesToExport = @('Get-PSARelaySample')
    CmdletsToExport = @()
}
