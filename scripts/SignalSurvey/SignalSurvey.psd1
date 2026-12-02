@{
    RootModule = 'Summary.psm1'
    ModuleVersion = '1.0.0'
    NestedModules = @('./Modules/Measurements.psm1')
    FunctionsToExport = @('Get-PSASignalReading', 'Get-PSASurveySummary')
    AliasesToExport = @('Get-PSASignal')
    CmdletsToExport = @()
}
