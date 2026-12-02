function Get-PSASurveySummary {
    param([string] $Site)

    [pscustomobject]@{
        Site = $Site
        ReadingGroups = 3
        Status = 'Ready to review'
    }
}
