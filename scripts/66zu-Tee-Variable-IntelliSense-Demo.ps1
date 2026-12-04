#region @1 Relay link budget
# Put the caret after Sig below. Ctrl+Space and Tab restore the full quoted field.
# You do not need to run this region first.
'[
    {"Station":"North Beacon","Link":{"Signal dB":-38,"Noise dB":-91}},
    {"Station":"Pilot Pier","Link":{"Signal dB":-62,"Noise dB":-93}}
]' |
    ConvertFrom-Json |
    Tee-Object -Variable relayRows |
    Select-Object Station |
    Out-Null

# The saved rows still have Link, even though the visible projection does not.
$relayRows[1].Link.'Signal dB' # -62 for Pilot Pier
#endregion
