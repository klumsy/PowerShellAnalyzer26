# Delete the first number and type 17, then .5. Keep the caret at the end
# of the number and press Ctrl+Shift+Space if method help is not already open.
# The card moves from the int overload to the double overload.
# Page Up/Down still lets you browse and keep a different overload selected.
#region @1  Clamp the reported reading
[Math]::Max(17.5, 12)
#endregion

# Place the caret after the closing quote, before the parenthesis.
# Ctrl+Shift+Space selects the constructor overload that accepts a string.
#region @2  Start a briefing label
[System.Text.StringBuilder]::new('North Quay').ToString()
#endregion

# Try method help before running this region. Place the caret just after the
# opening parenthesis of Append and press Ctrl+Shift+Space. The card can use
# the adjacent declaration without constructing the StringBuilder.
#region @3  Help for a new draft variable
$psaRelayLabel = [System.Text.StringBuilder]::new('Relay')
$null = $psaRelayLabel.Append(' North')
$psaRelayLabel.ToString()
#endregion
