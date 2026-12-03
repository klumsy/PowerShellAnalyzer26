#region @1 Render a streamed HTML report
@(
    [pscustomobject]@{ Station = 'Harbor relay'; Reading = 42; State = 'Nominal' }
    [pscustomobject]@{ Station = 'Summit gate'; Reading = 58; State = 'Inspect' }
    [pscustomobject]@{ Station = 'West pier'; Reading = 37; State = 'Nominal' }
) | ConvertTo-Html -Title 'Station Readings'

# This is a separate result, not part of the HTML page.
'Three station readings captured.'
#endregion

#region @2 Render the readings as streamed XML
@(
    [pscustomobject]@{ Station = 'Harbor relay'; Reading = 42; State = 'Nominal' }
    [pscustomobject]@{ Station = 'Summit gate'; Reading = 58; State = 'Inspect' }
    [pscustomobject]@{ Station = 'West pier'; Reading = 37; State = 'Nominal' }
) | ConvertTo-Xml -As Stream -Depth 2 -NoTypeInformation

# In XML > Elements > XPath, try /Objects/Object[2]/Property[@Name='State'].
# The original XML chunks are still separate rows in Results Explorer.
'Three station readings captured as XML.'
#endregion
