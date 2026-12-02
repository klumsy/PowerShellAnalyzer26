# Select region @3, including its first and last lines, and press Ctrl+F11.
Write-Output 'Before the reading: whole-script run only'

#region @3 Calculate a station reading
$station = 'North relay'
$reading = 40
$reading += 2
[pscustomobject]@{ Station = $station; Reading = $reading; Status = 'Nominal' }
#endregion

Write-Output 'After the reading: whole-script run only'
