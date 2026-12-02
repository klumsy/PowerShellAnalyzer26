# Put the caret on $reading += 7, then press Ctrl+Alt+F9.
# Leave the condition blank or enter $reading -eq 24. Press F5.
# At the stop, Locals shows 24: the first assignment ran, the other two did not.

#region @1 Relay calculation
$reading = 24; $reading += 7; $reading *= 2
[pscustomobject]@{ Station = 'North Relay'; FinalReading = $reading }
#endregion
