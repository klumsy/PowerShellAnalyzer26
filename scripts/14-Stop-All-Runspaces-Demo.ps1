# Run Ctrl+1 in one runspace and Ctrl+2 in another.
# Select an idle tab, then choose Run > Stop All to review both active runs.

#region @1 Stream the import stages
foreach ($stage in 1..16) {
    Write-Progress -Id 7 -Activity 'Fleet import' -Status "Stage $stage of 16" -PercentComplete ($stage * 100 / 16)
    [pscustomobject]@{ Stage = $stage; Source = 'Fleet inventory'; State = 'Read' }
    Start-Sleep -Seconds 4
}
Write-Progress -Id 7 -Activity 'Fleet import' -Completed
#endregion

#region @2 Wait for an inventory decision
Write-Output 'Inventory review is ready.'
$decision = Read-Host 'Record an inventory decision'
[pscustomobject]@{ Review = 'Inventory'; Decision = $decision }
#endregion
