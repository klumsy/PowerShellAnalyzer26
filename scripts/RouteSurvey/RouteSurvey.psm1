enum PsaSurveyStatus { Pending; Verified; NeedsReview }

class PsaSurveyCheckpoint {
    [string] $Station
    [double] $Depth
    [PsaSurveyStatus] $Status

    PsaSurveyCheckpoint([string] $station, [double] $depth) {
        $this.Station = $station
        $this.Depth = $depth
        $this.Status = [PsaSurveyStatus]::Pending
    }

    [string] Describe() {
        return '{0}: {1} m ({2})' -f $this.Station, $this.Depth, $this.Status
    }

    [string] Describe([string] $label, [int] $places) {
        return '{0} | {1}: {2} m ({3})' -f $label, $this.Station, [Math]::Round($this.Depth, $places), $this.Status
    }
}

function Get-PSASurveySummary {
    [CmdletBinding()]
    param([string]$Region = 'Coastal')

    [pscustomobject]@{ Region = $Region; ActiveRoutes = 3 }
}
