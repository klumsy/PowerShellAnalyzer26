@{
    ModuleVersion = '1.0.0'
    NestedModules = @(@{
        ModuleName = './Parts/Runway.psd1'
        RequiredVersion = '1.4.0'
        GUID = '86c992a1-ad20-46d5-99bf-e78a2d4ebfe2'
    })
    FunctionsToExport = @('Get-PSARunwayTelemetry')
    AliasesToExport = @('psaRunway')
    CmdletsToExport = @()
    VariablesToExport = @()
}
