# Open the repository as a workspace and set the selected runspace location to its root.
# Before running, try Ctrl+Space after North, Ctrl+Shift+Space inside the value,
# or Alt+F12 on Get-PSADispatchPlan. The editor does not run Import-Module.

Import-Module './scripts/RouteDispatch/RouteDispatch.psd1'
RouteDispatch\Get-PSADispatchPlan -Region 'North Harbor' -Priority Routine
