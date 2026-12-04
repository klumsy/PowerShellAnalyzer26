# Open the scripts folder as the workspace. Complete 'Harbor' on the last line before running.
# The editor reads the saved resources for keys without running this region.
#region @1 Fleet labels
$fleetLabels = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '66zp-Fleet [north].strings') |
    ConvertFrom-StringData -Delimiter ':'
$fleetLabels['Harbor''s relay']
#endregion
