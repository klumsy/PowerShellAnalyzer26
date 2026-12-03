# Press Ctrl+Space after "Firm" in the last line before running this script.
# The field comes from the JSON, not from a live variable or a loaded file.
#region @1 Inspect a relay profile
$relay = @'
{
  "Name": "Alder Ridge",
  "Profile": {
    "Sensors": [
      { "Id": "Coastal-01", "Firmware Version": "4.2", "SignalDb": 42 },
      { "Id": "Coastal-02", "Firmware Version": "4.1", "SignalDb": 37 }
    ]
  }
}
'@ | ConvertFrom-Json

$relay.Profile.Sensors[0].'Firmware Version'
#endregion
