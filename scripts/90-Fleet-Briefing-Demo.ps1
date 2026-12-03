# Fleet briefing | synthetic telemetry for an offline REPL demo
# Run Ctrl+1 first, then use Ctrl+2 through Ctrl+4 to explore the same objects.

#region @1 Inspect the object pipeline
$fleet = @'
Name,Tier,Region,Ready,Draining,Offline,P95Ms
Gateway,Edge,us-west,42,6,0,91
Catalog,Core,us-east,36,3,0,106
Checkout,Core,us-east,28,9,2,184
Search,Edge,eu-west,51,4,0,117
Fulfillment,Core,eu-west,32,7,0,142
Telemetry,Platform,us-west,47,2,0,75
Scheduler,Platform,us-east,24,8,1,162
'@ | ConvertFrom-Csv | ForEach-Object {
    [pscustomobject]@{
        Name   = $_.Name
        Tier   = $_.Tier
        Region = $_.Region
        State  = if ([int]$_.Offline) { 'Watch' } else { 'Ready' }
        P95Ms  = [int]$_.P95Ms
        Pool   = [pscustomobject]@{
            Ready    = [int]$_.Ready
            Draining = [int]$_.Draining
            Offline  = [int]$_.Offline
        }
    }
}

$fleet | Sort-Object Tier, Name
#endregion

#region @2 Read the rollout manifest
$nodes = foreach ($service in $fleet) {
    @"
  <service name="$($service.Name)" region="$($service.Region)" state="$($service.State)">
    <worker-pool ready="$($service.Pool.Ready)" draining="$($service.Pool.Draining)" offline="$($service.Pool.Offline)" />
    <latency percentile="95" unit="ms">$($service.P95Ms)</latency>
  </service>
"@
}

[xml]@"
<rollout id="wave-07" environment="staging">
$($nodes -join "`n")
</rollout>
"@
#endregion

#region @3 Chart service latency
# Click a bar to inspect the whole service; Show in Results reveals the same output.
$fleet |
    Sort-Object P95Ms -Descending |
    Out-PSAchart
#endregion

#region @4 Render the deployment briefing
$ready = ($fleet.Pool.Ready | Measure-Object -Sum).Sum
$watch = @($fleet | Where-Object State -eq 'Watch')
$p95 = $fleet | Measure-Object -Property P95Ms -Maximum
$capacity = $fleet | Sort-Object { $_.Pool.Ready } -Descending | Select-Object -First 4
$maxReady = $capacity[0].Pool.Ready
$bars = foreach ($service in $capacity) {
    $percent = [math]::Round(100 * $service.Pool.Ready / $maxReady)
    @"
<div class="bar-row"><span>$($service.Name)</span><div class="track"><div style="width:$percent%"></div></div><b>$($service.Pool.Ready)</b></div>
"@
}
$alerts = foreach ($service in $watch | Sort-Object P95Ms -Descending) {
    @"
<li><b>$($service.Name)</b><span>$($service.Region) &middot; $($service.Pool.Offline) offline &middot; $($service.P95Ms) ms p95</span></li>
"@
}

@"
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Fleet rollout briefing</title>
<style>
  * { box-sizing: border-box; }
  body { margin: 0; background: #111c22; color: #f5f0e4; font: 13px ui-sans-serif, system-ui, sans-serif; }
  main { max-width: 1050px; margin: auto; padding: 20px clamp(16px, 3vw, 36px); }
  header { display: flex; justify-content: space-between; align-items: flex-start; gap: 1rem; }
  .kicker { color: #84e6ce; font: 700 10px ui-monospace, monospace; letter-spacing: .19em; text-transform: uppercase; }
  h1 { margin: 4px 0 1px; font: 400 clamp(30px, 5vw, 47px)/1 Georgia, serif; letter-spacing: -.035em; }
  p { margin: 6px 0 0; color: #b6c7cd; }
  .pill { color: #ffc486; background: #302820; border: 1px solid #5e482d; border-radius: 100px; padding: 7px 11px; white-space: nowrap; }
  .metrics { display: grid; grid-template-columns: repeat(3, 1fr); gap: 8px; margin: 15px 0 9px; }
  .metric, article { background: #19272e; border: 1px solid #31444b; border-radius: 9px; padding: 10px 13px; }
  .metric strong { display: block; font-size: 24px; font-variant-numeric: tabular-nums; }
  .metric small { color: #bdced2; }
  .panels { display: grid; grid-template-columns: 1.35fr 1fr; gap: 8px; }
  h2 { font-size: 13px; margin: 0 0 7px; }
  .bar-row { display: grid; grid-template-columns: 75px 1fr 22px; gap: 8px; align-items: center; margin: 5px 0; font-size: 11px; }
  .track { height: 6px; border-radius: 8px; background: #293e45; overflow: hidden; }
  .track div { height: 100%; border-radius: inherit; background: linear-gradient(90deg, #3ea793, #92efd6); }
  .bar-row b { text-align: right; }
  ul { padding: 0; margin: 0; list-style: none; }
  li { border-left: 2px solid #ffb371; padding-left: 8px; margin: 7px 0; font-size: 11px; }
  li span { display: block; color: #bdced2; }
  footer { margin-top: 9px; color: #98aeb6; font: 10px ui-monospace, monospace; }
  @media (max-width: 570px) { .panels { grid-template-columns: 1fr; } }
</style>
</head>
<body>
<main>
  <header>
    <div>
      <div class="kicker">Platform operations / staging</div>
      <h1>Fleet rollout briefing</h1>
      <p>Worker capacity and service health across three regions.</p>
    </div>
    <div class="pill">Wave 07 &middot; Monitor</div>
  </header>
  <section class="metrics" aria-label="Fleet metrics">
    <div class="metric"><strong>$ready</strong><small>Workers ready</small></div>
    <div class="metric"><strong>$($fleet.Count)</strong><small>Services tracked</small></div>
    <div class="metric"><strong>$($p95.Maximum) ms</strong><small>Highest service p95</small></div>
  </section>
  <section class="panels" aria-label="Capacity and alerts">
    <article><h2>Ready workers / top pools</h2>$($bars -join "`n")</article>
    <article><h2>Watch list / $($watch.Count) services</h2><ul>$($alerts -join "`n")</ul></article>
  </section>
  <footer>SYNTHETIC TELEMETRY &middot; POWERSHELL OBJECTS &rarr; HTML</footer>
</main>
</body>
</html>
"@ | Out-PSAhtml
#endregion
