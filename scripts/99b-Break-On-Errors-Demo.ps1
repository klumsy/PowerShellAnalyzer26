# Enable Debug > Break on Errors, then press F5. No line breakpoint is needed.
# In the private debugger, check Break on Errors, start the saved script,
# then Continue from its entry to reach the error.
# With Continue, Write-Error reports the error and the survey runs to completion.
# Open Errors in the transcript or private debugger to review the reported source and stack.
# For the terminating case, use Debug with Arguments: {"Terminating":true}.
param([switch] $Terminating)

$station = 'North Ridge'
$lastReading = 41
$pending = 3

if ($Terminating) {
    throw "No readings are available for $station"
}

Write-Error "No new readings are available for $station"

[pscustomobject]@{
    Station     = $station
    LastReading = $lastReading
    Pending     = $pending
}
