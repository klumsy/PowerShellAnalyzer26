# Set a breakpoint on the marked assignment and press F5.
# In Locals, select snapshot and press Enter. Expand Samples, then [1].
# Pin O'Brien status. Press F10 to see the pin update without reading Probe.
# Continue, then open Debug > Stop History. Select the earlier stop and use
# View Members on snapshot to see Checking, even though the script set Stable.
# Return to Locals and set that frame as the baseline. Choose the later stop,
# select snapshot, then Compare Members to see the change at its stored path.

function Invoke-RelayProbe {
    $snapshot = [pscustomobject]@{
        Station = 'North relay'
        Samples = @(24, @{ 'O''Brien status' = 'Checking'; Retry = 2 })
        Channel = 'Telemetry'
    }
    $snapshot | Add-Member ScriptProperty Probe { $script:getterCalls++; throw 'Do not read this getter' }
    $snapshot.Samples[1]['O''Brien status'] = 'Stable' # Set breakpoint here
    $null = $snapshot
}

function Invoke-RelaySurvey {
    $snapshot = @{ Station = 'Survey controller'; Samples = @('Caller sample') }
    Invoke-RelayProbe
}

$script:getterCalls = 0
Invoke-RelaySurvey
"Getter calls: $script:getterCalls"
