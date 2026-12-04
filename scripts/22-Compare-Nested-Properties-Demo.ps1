# Run @1, then choose Set Comparison Baseline in the Properties header menu.
# Run @2 and choose Compare with Baseline. Try filtering for Samples or Service notes.
# Select the notes row and press Enter to read or copy the complete captured text.
# Both arrays have three items, but slot 1 changed. Map order is not a value change.
# Run the whole script to compare the two outputs directly in Grouped Results.

#region @1 Baseline relay
[pscustomobject]@{
    Name = 'Relay baseline'
    Phase = [pscustomobject]@{ State = 'Warm'; Owner = 'Field Ops' }
    Samples = @(9, 12, 15)
    Metrics = [ordered]@{ East = 32; West = 41 }
    'Service notes' = @'
Harbor relay 07 | Morning inspection

The north cabinet passed the overnight temperature check.
Keep the south circuit in standby until the permit arrives.
'@
}
#endregion

#region @2 Follow-up relay
[pscustomobject]@{
    Name = 'Relay follow-up'
    Phase = [pscustomobject]@{ State = 'Ready'; Owner = 'Field Ops' }
    Samples = @(9, 18, 15)
    Metrics = [ordered]@{ West = 41; East = 37 }
    'Service notes' = @'
Harbor relay 07 | Afternoon inspection

The north cabinet passed the overnight temperature check.
Permit approved. Transfer the south circuit after the 16:30 handoff.
'@
}
#endregion
