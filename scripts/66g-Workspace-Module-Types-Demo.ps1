using module RouteSurvey

# Add this repository's scripts directory to PSModulePath in the REPL.
# In the editor, erase the end of a type or member and press Ctrl+Space.
# Try PsaSurveyChe..., ::Ver..., and .Des... before running anything.
# Type the opening parenthesis after ::new or .Describe to see signatures.
# Press Ctrl+Shift+Space inside the call to reopen help; PgUp/PgDn browses overloads.
# Press Alt+F12 on PsaSurveyCheckpoint, new, or Verified to open its definition.
# Run the whole script so PowerShell processes its using statement.

#region @1 Survey checkpoint
$checkpoint = [PsaSurveyCheckpoint]::new('North Pier', 43)
$checkpoint.Status = [PsaSurveyStatus]::Verified
$checkpoint.Describe('Sounding', 1)
$checkpoint
#endregion
