# Open this saved script with Debug > Start Owned Script Debugger.
# Copy workspace breakpoints and Continue to the marked statement.
# In Locals, select $snapshot and press Enter. Expand Sensors and [0].
# Then select the caller in Call Stack to compare its own $snapshot.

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
    $null = $snapshot # Set a breakpoint here.
}

$snapshot = [pscustomobject]@{
    Station = 'Operations'
    Sensors = @('North Quay', 'West Dock')
    State = 'Review'
}
Inspect-Relay
'Relay inspection complete.'
