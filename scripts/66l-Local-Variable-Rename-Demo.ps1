# Put the caret on $displayArgs and choose Search > Rename Local Variable.
# Enter reportArgs and review the assignment, interpolation, and splat.
# The comment and the same name in Get-RegionalLabel stay unchanged.

#region @1 Report
function Show-RouteReport {
    $displayArgs = @{ InputObject = 'Route: Pacific Northwest' }
    "Preparing $($displayArgs.InputObject) for the report"
    Write-Output @displayArgs
}

Show-RouteReport
#endregion

#region @2 Independent function
function Get-RegionalLabel {
    $displayArgs = 'Regional operations'
    $displayArgs
}

Get-RegionalLabel
#endregion
