#region @1 Route report and named argument
function Get-RelayReport {
    [CmdletBinding()]
    param(
        [Alias('Delay')][ValidateRange(1, 90)][int] $Timeout = 7,
        [string] $Station = 'East relay'
    )

    [pscustomobject]@{
        Station = $Station
        Timeout = $Timeout
    }
}

# Place the caret on -Delay and press Alt+F12 to jump to $Timeout.
# Shift+F12 shows both argument sites. At $Timeout in param(), use
# Find Parameter Call Sites from the editor context menu for the same list.
Get-RelayReport -Delay:12 -Station 'North relay'
#endregion

#region @2 Navigate a splatted argument
# Alt+F12 on 'Delay' inside the hashtable jumps to the same parameter.
$options = @{ 'Delay' = 20; Station = 'South relay' }
Get-RelayReport @options
#endregion
