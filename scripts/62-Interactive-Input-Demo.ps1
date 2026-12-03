# In PowerShell Analyzer, use Ctrl+1 through Ctrl+9 to run a single example.
# Use made-up input for this demo.

#region @1 Label a report
$label = Read-Host -Prompt 'Night shift report label'
[pscustomobject]@{
    Label     = $label
    Station   = 'Harbor North'
    Readings  = 24
    Status    = 'Ready for review'
}
#endregion

#region @2 Confirm a draft
$choices = [System.Management.Automation.Host.ChoiceDescription[]]@(
    [System.Management.Automation.Host.ChoiceDescription]::new('&Keep draft', 'Leave the synthetic report as a draft.'),
    [System.Management.Automation.Host.ChoiceDescription]::new('&Mark reviewed', 'Change the synthetic report status to reviewed.')
)
$answer = $Host.UI.PromptForChoice('Review report', 'Choose a status for the synthetic report.', $choices, 0)
[pscustomobject]@{
    Report    = 'Harbor North'
    Status    = @('Draft', 'Reviewed')[$answer]
}
#endregion

#region @3 Try masked input
$sample = Read-Host -Prompt 'Enter a made-up code' -AsSecureString
try {
    [pscustomobject]@{ CharactersReceived = $sample.Length; Masked = $true }
}
finally {
    $sample.Dispose()
}
#endregion

#region @4 Build a sample credential locally
$demoCredential = Get-Credential -Title 'Demo credential' -UserName 'demo-operator' `
    -Message 'Use a made-up password. This example does not sign in anywhere.'
try {
    [pscustomobject]@{
        CredentialType     = $demoCredential.GetType().Name
        UserNameCharacters = $demoCredential.UserName.Length
        PasswordCharacters = $demoCredential.Password.Length
    }
}
finally {
    $demoCredential.Password.Dispose()
    Remove-Variable demoCredential
}
#endregion

#region @5 Supply a command's mandatory parameters
function New-HarborDispatch {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, HelpMessage = 'Station ID, for example HARBOR-04.')]
        [ValidatePattern('^HARBOR-[0-9]{2}$')]
        [string] $Station,

        [Parameter(Mandatory, HelpMessage = 'Number of readings received, from 1 to 32.')]
        [ValidateRange(1, 32)]
        [int] $ReadingCount,

        [Parameter(Mandatory, HelpMessage = 'Choose False to retain a draft.')]
        [bool] $MarkReviewed
    )

    [pscustomobject]@{
        Station   = $Station
        Readings  = $ReadingCount
        Status    = if ($MarkReviewed) { 'Reviewed' } else { 'Draft' }
    }
}
New-HarborDispatch
#endregion

#region @6 Choose a default or skip an optional field
$fields = [System.Collections.ObjectModel.Collection[System.Management.Automation.Host.FieldDescription]]::new()
$interval = [System.Management.Automation.Host.FieldDescription]::new('Interval')
$interval.Label = 'Interval (minutes)'
$interval.HelpMessage = 'Choose Use default for 15 minutes, or enter a different interval.'
$interval.SetParameterType([int])
$interval.DefaultValue = [psobject] 15
$fields.Add($interval)

$note = [System.Management.Automation.Host.FieldDescription]::new('Note')
$note.IsMandatory = $false
$note.HelpMessage = 'Skip the note, or supply text. An explicit empty note is still a value.'
$fields.Add($note)

$answers = $Host.UI.Prompt('Schedule the next reading', 'Configure the synthetic harbor report.', $fields)
[pscustomobject]@{
    IntervalMinutes = $answers['Interval']
    NoteSupplied    = $answers.ContainsKey('Note')
    Note            = $answers['Note']
}
#endregion

#region @7 Bind a credential beside other mandatory parameters
function New-SyntheticReviewBatch {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, HelpMessage = 'Use a made-up account and password. This does not sign in anywhere.')]
        [pscredential] $Reviewer,

        [Parameter(Mandatory, HelpMessage = 'How many reports are in this batch?')]
        [ValidateRange(1, 20)]
        [int] $ReportCount
    )

    try {
        [pscustomobject]@{
            Source             = 'Harbor review demo'
            Reports            = $ReportCount
            CredentialType     = $Reviewer.GetType().Name
            PasswordCharacters = $Reviewer.Password.Length
        }
    }
    finally {
        $Reviewer.Password.Dispose()
    }
}
New-SyntheticReviewBatch
#endregion

#region @8 Supply ordered stops and reading counts
function New-HarborRoute {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, HelpMessage = 'Add one stop per row. Try Pier, East as a single item.')]
        [string[]] $Stops,

        [Parameter(Mandatory, HelpMessage = 'Add the individual counts as whole numbers.')]
        [int[]] $Readings
    )

    [pscustomobject]@{
        Stops         = $Stops -join ' > '
        StopCount     = $Stops.Length
        ReadingCount  = $Readings.Length
        TotalReadings = ($Readings | Measure-Object -Sum).Sum
    }
}
New-HarborRoute
#endregion

#region @9 Select several sections for a report
$reportSections = @('Station summary', 'Raw readings', 'Plot', 'Maintenance notes', 'Operator comments')
$options = [System.Management.Automation.Host.ChoiceDescription[]]@(
    [System.Management.Automation.Host.ChoiceDescription]::new('&Station summary', 'Show the site and the most recent reading.')
    [System.Management.Automation.Host.ChoiceDescription]::new('&Raw readings', 'Include the unformatted reading values.')
    [System.Management.Automation.Host.ChoiceDescription]::new('&Plot', 'Include the signal trend chart.')
    [System.Management.Automation.Host.ChoiceDescription]::new('&Maintenance notes', 'Include simulated station maintenance.')
    [System.Management.Automation.Host.ChoiceDescription]::new('&Operator comments', 'Include a synthetic shift handoff.')
)
$selection = @($Host.UI.PromptForChoice('Harbor report sections', 'Select any combination, or clear every choice.', $options, [int[]](0, 2)))
[pscustomobject]@{
    Station      = 'Harbor North'
    SectionCount = $selection.Count
    Sections     = @($selection | ForEach-Object { $reportSections[$_] }) -join ', '
}
#endregion
