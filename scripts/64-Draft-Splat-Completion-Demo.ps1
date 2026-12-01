# Before running, put the caret after Out in 'OutputColor' and press Ctrl+Space.
# The explicit -Dock argument is an alias for Station, so only ByStation's
# OutputColor matches. OutputFormat belongs to the other parameter set.
# Press Tab to accept the key without changing its quotes or value.
# To try splat variable completion, replace @briefing on the last line with @.
# Select @briefing and press Tab. The following -Verbose stays in the draft.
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

$briefing = @{ 'OutputColor' = 'Amber' }
Get-DockBriefing -Dock 'North Quay' @briefing -Verbose
