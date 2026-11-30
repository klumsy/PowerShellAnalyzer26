function Invoke-SensorCheck([int]$Depth, [int]$Sample) {
    $aReading = "Warming up: $Sample/$Depth"
    $bLimit = 42
    $cSensor = [PowerShellAnalyzer.Tests.DebuggerDataTipTrap]::new()
    $dStatus = 1

    $null = $aReading # before sample
    $aReading = "Online: $Sample/$Depth"
    $dStatus = '1'
    Set-Variable -Name eSignal -Value 'Strong'
    if ($Depth -gt 0) { Invoke-SensorCheck ($Depth - 1) $Sample }
    $null = $aReading # after sample
    $null = $dStatus
}

foreach ($sample in 1,2) { Invoke-SensorCheck 1 $sample }
