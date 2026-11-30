# In PowerShell Analyzer, use Ctrl+1 through Ctrl+4 to run a single example.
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
