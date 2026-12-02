# Select text from the editor and choose Run > Run Selection (Cmd/Ctrl+Enter).
# Try selecting only [Math]::Pow(2, 5) below. Neither adjacent command should run.
'Before calculation'; [Math]::Pow(2, 5); 'After calculation'

# Select both lines of the assignment and object below to inspect one result.
$reading = 42
[pscustomobject]@{ Station = 'North relay'; Reading = $reading; State = 'Nominal' }

# F7 runs the current physical line, regardless of highlighting.
$reading
