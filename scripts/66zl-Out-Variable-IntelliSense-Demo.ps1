# Save the original rows while producing a smaller console view.
# Before running, use Ctrl+Space inside the Signal dB member in either region.

#region @1 Harbor readings
'[
    {"Station":"North Beacon","Zone":"Harbor","Link":{"Signal dB":-38,"Band":"VHF"}},
    {"Station":"Pilot Pier","Zone":"Harbor","Link":{"Signal dB":-62,"Band":"UHF"}}
]' |
    ConvertFrom-Json -OutVariable stations |
    Select-Object Station, Zone

$stations[1].Link.'Signal dB'
#endregion

#region @2 Reuse a CSV capture
@'
Station,Signal dB,Band
North Beacon,-38,VHF
Pilot Pier,-62,UHF
Alder Point,-47,VHF
'@ |
    ConvertFrom-Csv -ov readings |
    Out-Null

$readings | Select-Object -Property Station, 'Signal dB'
#endregion
