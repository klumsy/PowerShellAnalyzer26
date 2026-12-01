# Open this saved script with Debug > Start Owned Script Debugger.
# Copy workspace breakpoints and Continue to the marked statement.
# In Locals, select $snapshot and press Enter. Expand Sensors and [0].
# Select Reading and click Pin to track it. Step Over to see its new capture.
# Return to Locals and select the caller in Call Stack to compare its own $snapshot.

function Inspect-Relay {
    $snapshot = [pscustomobject]@{
        Station = 'North Quay'
        Sensors = @(
            [ordered]@{ Name = 'Tide gauge'; Reading = 2.4; Unit = 'm' },
            [ordered]@{ Name = 'Wind vane'; Reading = 13; Unit = 'kn' }
        )
        State = 'Online'
    }
    $snapshot | Add-Member ScriptProperty LiveProbe { 'Only read by an explicit evaluation' }
    $snapshot.Sensors[0]['Reading'] = 2.55 # Set a breakpoint here.
    $null = $snapshot
}

$snapshot = [pscustomobject]@{
    Station = 'Operations'
    Sensors = @('North Quay', 'West Dock')
    State = 'Review'
}
Inspect-Relay
'Relay inspection complete.'
