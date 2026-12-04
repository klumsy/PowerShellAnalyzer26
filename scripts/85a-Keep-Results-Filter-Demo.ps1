# Run @1. In Results Explorer, open Filter and enter Harbor.
# Enable Keep filter across runs, then Apply. Run @2, @3, and @4 in this runspace.

#region @1 Morning survey
[pscustomobject]@{ Station = 'North Harbor'; State = 'Warning'; LatencyMs = 54 }
[pscustomobject]@{ Station = 'South Harbor'; State = 'Ready'; LatencyMs = 16 }
[pscustomobject]@{ Station = 'Cliff Relay'; State = 'Ready'; LatencyMs = 12 }
#endregion

#region @2 Afternoon survey with new rows
[pscustomobject]@{ Station = 'Cliff Relay'; State = 'Warning'; LatencyMs = 49 }
[pscustomobject]@{ Station = 'Outer Harbor'; State = 'Ready'; LatencyMs = 19 }
[pscustomobject]@{ Station = 'North Harbor'; State = 'Ready'; LatencyMs = 22 }
#endregion

#region @3 Run with a different schema
# If you also filtered LatencyMs, the filter shows that this run did not capture it.
[pscustomobject]@{ Station = 'Harbor archive'; State = 'No latency recorded' }
#endregion

#region @4 Run with no output
# The filter remains available to edit or clear even without any rows.
Write-Verbose 'No relay changes since the previous survey.'
#endregion
