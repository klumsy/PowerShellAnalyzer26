#region @1 Display a live configuration and a separate view of its settings
$settings = [pscustomobject]@{
    Name = 'East relay'
    Timeout = 7
    Enabled = $true
}
$fleet = [pscustomobject]@{
    Name = 'Harbor station'
    Settings = $settings
    Relays = [object[]]@($settings)
    ByLocation = [ordered]@{ 'east/relay' = $settings }
}
$fleet
$settings
# In Properties select the Harbor station output, expand Settings,
# and choose the pencil (or Enter) on Timeout. Try setting it to 26.
#endregion

#region @2 Confirm the same live setting from the runspace
[pscustomobject]@{
    Station = $fleet.Name
    ConfiguredTimeout = $fleet.Settings.Timeout
    TimeoutByLocation = $fleet.ByLocation['east/relay'].Timeout
}
#endregion
