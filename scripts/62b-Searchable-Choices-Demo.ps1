#region @1 Select one station
# Type "commissioning" to find the final station by its help text.
$stations = [System.Management.Automation.Host.ChoiceDescription[]]@(
    foreach ($number in 1..192) {
        $helpText = if ($number -eq 192) { 'Outer relay commissioning' } else { 'Routine station survey' }
        [System.Management.Automation.Host.ChoiceDescription]::new(('Station {0:D3}' -f $number), $helpText)
    }
)
$picked = $Host.UI.PromptForChoice('Select a survey station', 'Choose one station for the daily report.', $stations, 0)
[pscustomobject]@{ Station = $stations[$picked].Label; ChoiceIndex = $picked }
#endregion

#region @2 Build a station checklist
# Two suggested picks remain checked even if the filter hides them.
$stations = [System.Management.Automation.Host.ChoiceDescription[]]@(
    foreach ($number in 1..192) {
        $helpText = if ($number % 17 -eq 0) { 'Battery review' } else { 'Routine station survey' }
        [System.Management.Automation.Host.ChoiceDescription]::new(('Station {0:D3}' -f $number), $helpText)
    }
)
$picked = @($Host.UI.PromptForChoice('Build a station checklist', 'Keep or edit the suggested stations.', $stations, [int[]](1, 37)))
foreach ($index in $picked) {
    [pscustomobject]@{ Station = $stations[$index].Label; ChoiceIndex = $index; Notes = $stations[$index].HelpMessage }
}
#endregion
