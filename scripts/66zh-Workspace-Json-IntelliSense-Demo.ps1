# With this saved file open in the workspace, press Ctrl+Space after End on the last line.
#region @1 Harbor release target from JSON
$releasePath = Join-Path $PSScriptRoot 'DeploymentData/relay.json'
$release = Get-Content -Raw -LiteralPath $releasePath |
    ConvertFrom-Json
$release.Deployment.Targets[1].Endpoint
#endregion
