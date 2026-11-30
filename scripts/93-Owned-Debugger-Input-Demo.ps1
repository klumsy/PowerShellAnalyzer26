# Open this saved file and choose Debug > Start Owned Script Debugger, then Start Saved Script.
# Supply synthetic input. The first form appears before the first executable line.
param(
    [Parameter(Mandatory, HelpMessage = 'Use a dock name such as North pier.')]
    [string] $Dock,

    [Parameter(Mandatory, HelpMessage = 'Enter a reading count from 1 to 32.')]
    [ValidateRange(1, 32)]
    [int] $ReadingCount,

    [Parameter(Mandatory, HelpMessage = 'Choose False to leave the report as a draft.')]
    [bool] $MarkReviewed
)

$status = if ($MarkReviewed) { 'Reviewed' } else { 'Draft' }
Write-Host "Preparing the $Dock report ($ReadingCount readings)."
$note = Read-Host -Prompt 'Review note (synthetic text)'
[pscustomobject]@{
    Dock     = $Dock
    Readings = $ReadingCount
    Status   = $status
    Note     = $note
}
