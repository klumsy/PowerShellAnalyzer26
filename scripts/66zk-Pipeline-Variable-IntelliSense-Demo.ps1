# Keep the original telemetry item even after projecting it to a smaller row.
# In either region, place the caret after "$station.Link." and press Ctrl+Space.

#region @1 Relay health report
'[
    {"Station":"North Beacon","Zone":"Harbor","Link":{"Signal dB":-38,"Band":"VHF"}},
    {"Station":"Pilot Pier","Zone":"Harbor","Link":{"Signal dB":-62,"Band":"UHF"}},
    {"Station":"Alder Point","Zone":"Coast","Link":{"Signal dB":-47,"Band":"VHF"}}
]' |
    ConvertFrom-Json -PipelineVariable station |
    Select-Object Station, Zone |
    ForEach-Object {
        [pscustomobject]@{
            Station  = $_.Station
            Zone     = $_.Zone
            SignalDb = $station.Link.'Signal dB'
            Band     = $station.Link.Band
        }
    }
#endregion

#region @2 Low signal alerts
'[
    {"Station":"North Beacon","Link":{"Signal dB":-38}},
    {"Station":"Pilot Pier","Link":{"Signal dB":-62}}
]' |
    ConvertFrom-Json -pv station |
    Select-Object Station |
    Where-Object { $station.Link.'Signal dB' -lt -55 }
#endregion
