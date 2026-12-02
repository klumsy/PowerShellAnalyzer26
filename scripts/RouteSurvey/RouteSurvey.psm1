function Get-PSASurveySummary {
    [CmdletBinding()]
    param([string]$Region = 'Coastal')

    [pscustomobject]@{ Region = $Region; ActiveRoutes = 3 }
}
