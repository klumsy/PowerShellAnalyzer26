using module './RouteDispatch/RouteDispatch.psd1'

# Before running this file, put the caret after "North" in the Region value.
# Ctrl+Space uses the local module's metadata without importing it.
RouteDispatch\Get-PSADispatchPlan -Region 'North Harbor' -Priority Routine
