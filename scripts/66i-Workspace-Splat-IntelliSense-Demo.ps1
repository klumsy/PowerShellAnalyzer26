using module './RouteDispatch/RouteDispatch.psd1'

# Open the repository folder in the workbench. Ctrl+Space inside a key
# or the quoted Region value uses the local command's declared parameters.
# Try after "North" in the Region value without importing or running the module.
$dispatch = @{
    Region = 'North Harbor'
    Priority = 'Routine'
}
RouteDispatch\Get-PSADispatchPlan @dispatch
