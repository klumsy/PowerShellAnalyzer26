# Set a breakpoint on the marked output line in Get-LinkReading.
# Press F5, then Continue through both stops. Open Debug > Stop History.
# Choose Invoke-RelaySurvey in Frame for Stop 1 and set it as the baseline.
# Choose Stop 2 and select the caller again. Its reading moved from 12 to 34;
# the executing function had an independent reading of 90 at both stops.

function Get-LinkReading {
    $reading = 90
    "Link probe: $reading ms" # Break here.
}

function Invoke-RelaySurvey {
    $station = 'North ridge'
    $reading = 12
    Get-LinkReading
    $reading = 34
    Get-LinkReading
    "Relay survey: $station, $reading ms"
}

Invoke-RelaySurvey
