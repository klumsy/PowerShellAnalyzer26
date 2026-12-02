# Run @1, group by Sector, then open Filter > Column filters in Results Explorer.
# In Signal, uncheck the text and Missing choices to keep only numeric 1.
# In Status, keep Ready and clear Hold; Apply filters once to combine both choices.
# Try the ordinary text filter for Harbor. Clear filter removes both kinds of filters.

#region @1 Relay status
[pscustomobject]@{ Name = 'Harbor';       Sector = 'North'; Status = 'Ready'; Signal = 1 }
[pscustomobject]@{ Name = 'Harbor text';  Sector = 'North'; Status = 'Ready'; Signal = '1' }
[pscustomobject]@{ Name = 'Harbor spare'; Sector = 'South'; Status = 'Hold';  Signal = 1 }
[pscustomobject]@{ Name = 'Ridge';        Sector = 'South'; Status = 'Ready'; Signal = 1 }
[pscustomobject]@{ Name = 'Cliff';        Sector = 'North'; Status = 'Ready' }
#endregion
