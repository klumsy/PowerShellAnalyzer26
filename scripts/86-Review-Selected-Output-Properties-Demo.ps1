# In Grouped Results, select North relay and Pier relay, including North relay's second occurrence.
# Right-click a selected row, open Properties for Selected Outputs, and change Threshold to 45.
# The three selected rows refer to two live objects. Ridge relay is not selected and stays unchanged.
#region @1 Emit editable relay settings
$psaNorthRelay = [pscustomobject]@{ Zone = 'Harbor'; Name = 'North relay'; Threshold = 30; Enabled = $true; Tags = @('primary', 'mesh') }
$psaPierRelay = [pscustomobject]@{ Zone = 'Harbor'; Name = 'Pier relay'; Threshold = 50; Enabled = $true; Tags = @('mesh') }
$psaRidgeRelay = [pscustomobject]@{ Zone = 'Ridge'; Name = 'Ridge relay'; Threshold = 60; Enabled = $false; Tags = @('reserve') }
$psaNorthRelay
$psaPierRelay
$psaNorthRelay
$psaRidgeRelay
#endregion

#region @2 Check the live objects after applying
# Expect thresholds of 45, 45 and 60 after applying to the two Harbor objects.
$psaNorthRelay, $psaPierRelay, $psaRidgeRelay | Select-Object Name, Threshold
#endregion
