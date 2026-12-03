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

#region @3 Inspect a nested setting at a debugger stop
function Invoke-StationReview {
    $relay = [pscustomobject]@{ Name = 'West relay'; Timeout = 7 }
    $station = [pscustomobject]@{
        Name = 'Lake station'
        Relays = [object[]]@($relay)
    }

    # Set a breakpoint on the next line and press F5. Pin $station.Relays[0].Timeout.
    # Select station in Locals, switch to Properties, and expand Relays and [0].
    # Edit Timeout with the pencil, then Continue to see the new value below.
    # In the private debugger, copy that breakpoint and choose Locals > View Value.
    # Expand Relays and [0], select Timeout, then click Set Value.
    $appliedTimeout = $station.Relays[0].Timeout
    [pscustomobject]@{
        Station = $station.Name
        AppliedTimeout = $appliedTimeout
        TimeoutThroughAlias = $relay.Timeout
    }
}

Invoke-StationReview
#endregion
