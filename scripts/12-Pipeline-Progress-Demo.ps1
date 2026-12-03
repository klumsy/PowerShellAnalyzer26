# Synthetic release work. No packages are downloaded or published.

#region @1 Parent, child and sibling progress
for ($step = 1; $step -le 12; $step++) {
    Write-Progress -Id 4 -Activity 'Deploy coastal relays' -Status 'Staging the release' `
        -PercentComplete ($step * 7) -SecondsRemaining (13 - $step)
    if ($step -lt 9) {
        Write-Progress -Id 5 -ParentId 4 -Activity 'Verify artifact' -Status 'Waiting for the package' `
            -CurrentOperation 'Compare package digest'
    } elseif ($step -eq 9) {
        Write-Progress -Id 5 -ParentId 4 -Activity 'Verify artifact' -Completed
    }
    Write-Progress -Id 6 -Activity 'Publish release notes' -Status 'Preparing preview' `
        -PercentComplete (25 + $step * 6)
    Start-Sleep -Milliseconds 850
}
Write-Progress -Id 4 -Activity 'Deploy coastal relays' -Completed
Write-Progress -Id 6 -Activity 'Publish release notes' -Completed
[pscustomobject]@{ Release = 'Coastal relay fleet'; Status = 'Demo complete' }
#endregion

#region @2 The same ID in a peer runspace
foreach ($percent in 15, 35, 65, 90) {
    Write-Progress -Id 4 -Activity 'Refresh chart samples' -Status 'Collecting relay readings' `
        -PercentComplete $percent
    Start-Sleep -Seconds 2
}
Write-Progress -Id 4 -Activity 'Refresh chart samples' -Completed
#endregion
