function Get-PSASurveyCheckpoint {
    [CmdletBinding()]
    param([ValidateSet('North Pier', 'South Pier')][string]$Station)

    [pscustomobject]@{ Station = $Station; SignalDb = -43; State = 'Ready' }
}

Set-Alias gpsCheckpoint Get-PSASurveyCheckpoint
Export-ModuleMember -Function Get-PSASurveyCheckpoint -Alias gpsCheckpoint
