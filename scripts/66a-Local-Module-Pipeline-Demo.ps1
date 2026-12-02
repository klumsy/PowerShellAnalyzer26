# Try Ctrl+Space after "North" before running the script.
# Ctrl+Shift+Space shows parameters; Alt+F12 opens the export in RouteDispatch.psm1.
begin {
    Import-Module "$PSScriptRoot/RouteDispatch/RouteDispatch.psd1"
}

process {
    RouteDispatch\Get-PSADispatchPlan -Region 'North Harbor' -Priority Routine
}
