Import-Module -Name "$PSScriptRoot/FieldReadings/FieldReadings.psd1"

# Before running, use Ctrl+Space after 'North' to complete the station.
# Alt+F12 on Get-FieldReading opens the public function that the alias exports.
# The calibration helper in Private is not offered as a module command.
FieldReadings\Get-FieldReading -Station 'North Ridge' -Samples 12
