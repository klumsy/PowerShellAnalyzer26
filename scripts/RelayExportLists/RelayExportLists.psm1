. "$PSScriptRoot/Readings.ps1"

function Get-PSARelaySchedule { 'Next survey: 09:30' }
function Get-PSARelayCalibration { 'Internal calibration' }

$additionalExports = 'Get-PSARelaySchedule', 'Get-PSARelayCalibration'
$publicExports = $script:ReadingExports + $additionalExports
$aliasExports = @('Get-PSARelaySample')

Set-Alias Get-PSARelaySample Get-PSARelayMeasurement
Export-ModuleMember -Function $publicExports -Alias $aliasExports
