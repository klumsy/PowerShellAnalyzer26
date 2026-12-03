# Put the caret after Fi in the call and press Ctrl+Space. Tab keeps the quotes.
# Try mistyping the suffix from that position and accepting the whole suggestion.
# These are suggestions, not validation. Try a different label in the command bar
# after running Ctrl+1, or try Get-PSARelayBrief -Site Fi and accept Fisher's Point.

#region @1 Relay briefing with suggested labels
function Get-PSARelayBrief {
    [CmdletBinding()]
    param(
        [Alias('Site')]
        [ArgumentCompletions('North Pier', 'Fisher''s Point', 'Price $tier')]
        [string]$Station
    )

    [pscustomobject]@{
        Station = $Station
        Status = 'Ready for review'
        Channels = @('Telemetry', 'Dispatch')
    }
}

Get-PSARelayBrief -Site "Fisher's Point"
#endregion
