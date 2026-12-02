@{
    RootModule = 'RouteSurvey.psm1'
    ModuleVersion = '1.0.0'
    RequiredModules = @(@{
        ModuleName = './Core/RouteSurveyCore.psd1'
        RequiredVersion = '1.2.0'
        GUID = 'bd6214bf-c216-4750-9eae-0ee114949edc'
    })
    FunctionsToExport = @('Get-PSASurveySummary')
    AliasesToExport = @()
}
