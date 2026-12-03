# Before running region 1, replace a 'Signal Strength' member with Sig and press Ctrl+Space.
# To try completion in another region, open that region in a fresh draft.

#region @1 Grouped console survey
@(
    [pscustomobject]@{ Station = 'Alder Wharf'; Region = 'North Sound'; Link = [pscustomobject]@{ 'Signal Strength' = -38 } }
    [pscustomobject]@{ Station = 'Briar Pier'; Region = 'North Sound'; Link = [pscustomobject]@{ 'Signal Strength' = -51 } }
    [pscustomobject]@{ Station = 'Cedar Point'; Region = 'Outer Coast'; Link = [pscustomobject]@{ 'Signal Strength' = -47 } }
) |
    Sort-Object Region, @{ Expression = { $_.Link.'Signal Strength' }; Descending = $true } |
    Format-Table -AutoSize -GroupBy @{ Label = 'Survey region'; Expression = { $PSItem.Region } } -Property Station, @{
        Label = 'Signal dBm'
        Expression = { $_.Link.'Signal Strength' }
        Width = 12
    }
#endregion

#region @2 HTML signal summary
'[{"Station":"Juniper Bluff","Link":{"Signal Strength":-42}},{"Station":"Maple Pier","Link":{"Signal Strength":-67}}]' |
    ConvertFrom-Json |
    ConvertTo-Html -Fragment -Property Station, @{
        Name = 'Signal dBm'
        Expression = { $_.Link.'Signal Strength' }
    } |
    Out-PSAhtml
#endregion

#region @3 Measure the original field
'[{"Link":{"Signal Strength":-38}},{"Link":{"Signal Strength":-54}}]' | ConvertFrom-Json |
    Measure-Object -Property { $PSItem.Link.'Signal Strength' } -Average -Minimum -Maximum
#endregion
