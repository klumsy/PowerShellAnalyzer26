#region @1 Render a streamed HTML report
@(
    [pscustomobject]@{ Station = 'Harbor relay'; Reading = 42; State = 'Nominal' }
    [pscustomobject]@{ Station = 'Summit gate'; Reading = 58; State = 'Inspect' }
    [pscustomobject]@{ Station = 'West pier'; Reading = 37; State = 'Nominal' }
) | ConvertTo-Html -Title 'Station Readings'

# This is a separate result, not part of the HTML page.
'Three station readings captured.'
#endregion

#region @2 View the matching XML
[xml]'<stations><station name="Harbor relay" reading="42"/><station name="Summit gate" reading="58"/><station name="West pier" reading="37"/></stations>'
#endregion
