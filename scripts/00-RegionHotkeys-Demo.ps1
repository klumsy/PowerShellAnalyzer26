# PowerShell Analyzer 2026
# Hotkey showcase for the document editor.

#region @1 Results
$services = @(
    [pscustomobject]@{ Name = "web-api";     Team = "platform"; Status = "Healthy"; Requests = 18240; Errors = 3;  P95Ms = 118; Region = "us-west" }
    [pscustomobject]@{ Name = "worker-sync"; Team = "platform"; Status = "Healthy"; Requests =  8450; Errors = 1;  P95Ms =  92; Region = "us-west" }
    [pscustomobject]@{ Name = "billing";     Team = "finance";  Status = "Warning"; Requests =  5210; Errors = 14; P95Ms = 211; Region = "us-east" }
    [pscustomobject]@{ Name = "identity";    Team = "core";     Status = "Healthy"; Requests = 12740; Errors = 0;  P95Ms =  76; Region = "us-east" }
    [pscustomobject]@{ Name = "reporting";   Team = "finance";  Status = "Blocked"; Requests =  2140; Errors = 29; P95Ms = 368; Region = "eu-west" }
    [pscustomobject]@{ Name = "search";      Team = "product";  Status = "Healthy"; Requests = 30110; Errors = 5;  P95Ms = 104; Region = "us-west" }
)

$services | Sort-Object Team, Name
#endregion

#region @2 Properties
[pscustomobject]@{
    Name = "Release-2026.03"
    Owner = [pscustomobject]@{
        Team = "Platform"
        Lead = "Avery"
        Slack = "#release-room"
    }
    Windows = @(
        [pscustomobject]@{ Name = "Canary"; Start = [datetime]"2026-03-16T09:00:00"; DurationMinutes = 30 }
        [pscustomobject]@{ Name = "Regional"; Start = [datetime]"2026-03-16T11:00:00"; DurationMinutes = 45 }
    )
    Flags = [System.IO.FileAttributes]::Directory -bor [System.IO.FileAttributes]::ReadOnly
    PercentComplete = 0.82
    Ready = $true
    Notes = "Dense nested object for the property pane."
}
#endregion

#region @3 HTML
$services |
    Select-Object Name, Team, Status, Requests, Errors, P95Ms, Region |
    Out-PSAhtml -Title "Service Health"
#endregion

#region @4 XML
[xml]@"
<deployment environment="demo">
  <service name="web-api" team="platform" status="Healthy">
    <metrics requests="18240" errors="3" p95Ms="118" />
  </service>
  <service name="billing" team="finance" status="Warning">
    <metrics requests="5210" errors="14" p95Ms="211" />
  </service>
  <service name="reporting" team="finance" status="Blocked">
    <metrics requests="2140" errors="29" p95Ms="368" />
  </service>
</deployment>
"@
#endregion

#region @5 Chart
1..8 |
    ForEach-Object {
        [pscustomobject]@{
            Sprint = "S$($_)"
            Velocity = 26 + ($_ * 3)
        }
    } |
    Out-PSAchart
#endregion

#region @6 Help HTML
Get-HelpAsHtml Get-Process
#endregion
