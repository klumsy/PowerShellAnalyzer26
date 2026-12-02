# Run @1, then choose Set Comparison Baseline in the Properties header menu.
# Run @2 and choose Compare with Baseline. Try filtering for Samples.
# Both arrays have three items, but slot 1 changed. Map order is not a value change.

#region @1 Baseline relay
[pscustomobject]@{
    Name = 'Relay baseline'
    Phase = [pscustomobject]@{ State = 'Warm'; Owner = 'Field Ops' }
    Samples = @(9, 12, 15)
    Metrics = [ordered]@{ East = 32; West = 41 }
}
#endregion

#region @2 Follow-up relay
[pscustomobject]@{
    Name = 'Relay follow-up'
    Phase = [pscustomobject]@{ State = 'Ready'; Owner = 'Field Ops' }
    Samples = @(9, 18, 15)
    Metrics = [ordered]@{ West = 41; East = 37 }
}
#endregion
