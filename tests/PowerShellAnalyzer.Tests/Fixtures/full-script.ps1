$ProgressPreference = 'Continue'

Write-Output "script-start"
Write-Progress -Activity "Fixture Script" -Status "warming" -PercentComplete 25
Start-Sleep -Milliseconds 100

[pscustomobject]@{
    Name = "FixtureObject"
    Kind = "Script"
    Count = 2
}

[xml]'<root><item>fixture</item></root>'

Write-Output "script-end"
