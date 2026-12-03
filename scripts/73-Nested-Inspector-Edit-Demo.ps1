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

#region @4 Edit a nested collection while browsing live results
$relayRates = [ordered]@{ 'North pier' = 12; "O'Brien gate" = 24 }
$nightPlan = [pscustomobject]@{ Duty = 'Night relay'; Rates = $relayRates; Samples = [int[]](4, 7, 9) }
$stationPlan = [pscustomobject]@{
    Station = 'Harbor station'
    Plan = $nightPlan
    Stations = [ordered]@{ 'North Bay' = $nightPlan }
}
$stationPlan
$nightPlan
[pscustomobject]@{ Duty = 'Separate reference'; Rates = $relayRates }
# Select Harbor station in Properties. Expand Plan and use Edit Items on Rates
# or Samples. Try changing North pier to 46. The separate reference keeps 12.
# Expand Stations > North Bay to find the same Rates property through a map.
#endregion

#region @5 Reorder a mixed collection without replacing its objects
$relay = [pscustomobject]@{ Name = 'North pier'; Duty = 'Night relay'; Ready = $true }
$relaySteps = [object[]]@($relay, 7, 'inspect')
$relayMap = [ordered]@{ 'Primary relay' = $relay; Limit = 7 }
[pscustomobject]@{ Name = 'Editable plan'; Steps = $relaySteps; Relays = $relayMap }
[pscustomobject]@{ Name = 'Original reference'; Steps = $relaySteps; Relays = $relayMap }
# Select Editable plan, then open Edit Items on Steps. Move the relay to slot 1
# and change 7 to 46. Open Relays and try renaming Primary relay. The second
# result still points to the old collections; the relay object itself is unchanged.
#endregion

#region @6 Edit a typed list and a mixed ArrayList in a live report
$relayRatesList = [System.Collections.Generic.List[int]]::new()
$relayRatesList.AddRange([int[]](12, 24, 38))
$relayQueue = [System.Collections.ArrayList]::new()
[void]$relayQueue.Add([pscustomobject]@{ Station = 'North pier'; Task = 'Inspect mast'; Priority = 'High' })
[void]$relayQueue.Add(12)
[void]$relayQueue.Add('Confirm clearance')
$relayPlan = [pscustomobject]@{ Rates = $relayRatesList; Queue = $relayQueue }
[pscustomobject]@{ Station = 'Harbor maintenance'; Plan = $relayPlan }
[pscustomobject]@{ Station = 'Original references'; Rates = $relayRatesList; Queue = $relayQueue }
# Select Harbor maintenance in Properties. Expand Plan and open Edit Items on Rates or Queue.
# Try moving the relay in Queue, or change 12 to 46 in Rates. The original reference still has 12.
#endregion

#region @7 Compare the edited list against the original
[pscustomobject]@{
    EditedRates = $relayPlan.Rates -join ', '
    OriginalRates = $relayRatesList -join ', '
    CollectionType = $relayPlan.Rates.GetType().Name
    SameList = [object]::ReferenceEquals($relayPlan.Rates, $relayRatesList)
}
#endregion
