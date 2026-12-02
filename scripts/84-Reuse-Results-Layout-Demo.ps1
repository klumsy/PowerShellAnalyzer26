# Run @1. In grouped Results, put Station first, hide Output class,
# widen Station, group by Zone then Detail, and sort Rate descending.
# Use File > Results Layout > Save Results Layout.
# Open a second runspace, run @2, then use Apply Results Layout.
# Detail is unavailable, but Health stays. Try filtering for Ready first.

#region @1 Initial survey
[pscustomobject]@{ Station = 'North ridge'; Zone = 'West'; Rate = 12; Detail = 'Quick sweep' }
[pscustomobject]@{ Station = 'Hill relay'; Zone = 'West'; Rate = 34; Detail = 'Full survey' }
[pscustomobject]@{ Station = 'Plain tower'; Zone = 'East'; Rate = 55; Detail = 'Repeater' }
#endregion

#region @2 Follow-up survey
[pscustomobject]@{ Station = 'North ridge'; Zone = 'West'; Rate = 14; Health = 'Ready' }
[pscustomobject]@{ Station = 'Hill relay'; Zone = 'West'; Rate = 29; Health = 'Ready' }
[pscustomobject]@{ Station = 'Plain tower'; Zone = 'East'; Rate = 18; Health = 'Held' }
#endregion
