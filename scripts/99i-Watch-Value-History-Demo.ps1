# Add $relay.Status to Watch. Set a breakpoint on the first status update
# (line 10), then start debugging and Step Over twice. Open the watch row's
# Value History menu, set the oldest capture as the baseline, and select
# the latest to compare them. History remains available after Continue.

#region @1 Follow a relay through calibration
$relay = [pscustomobject]@{
    Name = 'Harbor relay'; Status = 'Queued'; Reading = 40
}
$relay.Status = 'Calibrating'
$relay.Status = 'Nominal'
$relay
#endregion
