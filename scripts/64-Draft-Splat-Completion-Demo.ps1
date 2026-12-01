# Before running, put the caret after Out in 'OutputColor' and press Ctrl+Space.
# Dock is an alias for Station, so only the ByStation set's OutputColor matches.
# Press Tab to accept the key without changing its quotes or value.
function Get-DockBriefing {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, ParameterSetName='ByStation')][Alias('Dock')][string]$Station,
        [Parameter(Mandatory, ParameterSetName='ByManifest')][string]$Manifest,
        [Parameter(ParameterSetName='ByStation')][string]$OutputColor,
        [Parameter(ParameterSetName='ByManifest')][string]$OutputFormat
    )

    [pscustomobject]@{
        Mode   = $PSCmdlet.ParameterSetName
        Source = if ($Station) { $Station } else { $Manifest }
        View   = if ($OutputColor) { $OutputColor } else { $OutputFormat }
        Status = 'Ready for review'
    }
}

$briefing = @{ Dock = 'North Quay'; 'OutputColor' = 'Amber' }
Get-DockBriefing @briefing
