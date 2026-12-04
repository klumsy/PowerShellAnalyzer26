# Before running either region, put the caret after 'Peak' within PeakMbps
# or after 'sta' within 'station-id', and press Ctrl+Space.

#region @1 Explore a saved fleet manifest
[xml]$fleet = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'XmlCompletion/Fleet.xml'))
$fleet.inventory.relay[1].Traffic.PeakMbps
#endregion

#region @2 Explore XML embedded in a draft
$draftFleet = [xml] @'
<inventory xmlns:s="urn:relay-survey">
    <s:relay station-id="north"><Traffic><PeakMbps>41</PeakMbps></Traffic></s:relay>
    <s:relay station-id="east"><Traffic><PeakMbps>112</PeakMbps></Traffic></s:relay>
</inventory>
'@
$draftFleet.inventory.relay[0].'station-id'
#endregion
