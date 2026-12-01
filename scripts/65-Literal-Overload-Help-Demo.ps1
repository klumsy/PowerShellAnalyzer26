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
