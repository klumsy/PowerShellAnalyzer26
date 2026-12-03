# Put the caret just after Col in 'CollectionChanged' and press Ctrl+Space before running.
# Tab replaces only the event name. Change it to 'CollectionTypo' to see a mid-token repair.
# Ctrl+1 runs the region, adds a relay to the in-memory roster, and returns the event details.

#region @1 Observe a change to the relay roster
[System.Collections.ObjectModel.ObservableCollection[string]]$roster = [System.Collections.ObjectModel.ObservableCollection[string]]::new()
Register-ObjectEvent -InputObject $roster -EventName 'CollectionChanged' -SourceIdentifier Psa26.RelayRoster
try {
    $roster.Add('North Pier')
    $change = Wait-Event -SourceIdentifier Psa26.RelayRoster -Timeout 2
    if ($change) {
        [pscustomobject]@{
            Roster = $change.SourceIdentifier
            Action = $change.SourceEventArgs.Action
            Relay = $change.SourceEventArgs.NewItems[0]
            Count = $roster.Count
        }
    }
} finally {
    Unregister-Event -SourceIdentifier Psa26.RelayRoster
    Remove-Event -SourceIdentifier Psa26.RelayRoster -ErrorAction Ignore
}
#endregion
