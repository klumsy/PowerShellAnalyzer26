# Select text from the editor and choose Run > Run Selection (Cmd/Ctrl+Enter).
# Try selecting only [Math]::Pow(2, 5) below. Neither adjacent command should run.
# Place the caret inside Pow and use Edit > Expand Selection to grow the selection.
# Edit > Shrink Selection reverses one step. Run only when the expression is highlighted.
'Before calculation'; [Math]::Pow(2, 5); 'After calculation'

# Select both lines of the assignment and object below to inspect one result.
$reading = 42
[pscustomobject]@{ Station = 'North relay'; Reading = $reading; State = 'Nominal' }

# F7 runs the current physical line, regardless of highlighting.
$reading

#region @1 Preview a multiline paragraph
# Place the caret on either line inside the here-string and press Ctrl+Shift+A.
# The blank line stays inside the selection, and nothing runs until you ask.
$report = @'
Harbor relay check

Status: ready for review
'@
$report | Out-String
#endregion
