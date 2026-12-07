# Fleet health | offline sample data for the workbench gallery
# Ctrl+1: group by Tier. Ctrl+2: select StackedColumn in the Chart tab.

#region @1 Inspect live service objects
$fleet = @'
Name,Tier,Region,Ready,Draining,Offline,P95Ms
Accounts,Core,us-east,37,3,0,91
Catalog,Core,us-east,36,3,0,106
Checkout,Core,us-east,28,9,2,184
Fulfillment,Core,eu-west,32,7,0,142
Payments,Core,us-west,40,4,0,112
Pricing,Core,eu-west,27,2,0,118
Archive,Data,eu-west,24,5,0,132
Events,Data,us-east,48,5,1,137
Ledger,Data,us-east,32,4,0,103
Replicator,Data,us-west,38,2,0,96
Warehouse,Data,eu-west,29,7,0,149
Assets,Edge,ap-south,44,4,0,104
Gateway,Edge,us-west,42,6,0,91
Identity,Edge,eu-west,35,3,0,93
Images,Edge,us-east,50,4,0,72
Search,Edge,eu-west,51,4,0,117
Webhooks,Edge,ap-south,30,8,1,166
Alerts,Operations,us-east,21,2,0,83
Audit,Operations,eu-west,20,3,0,128
Backups,Operations,us-west,22,2,0,132
Rollouts,Operations,us-west,28,4,0,111
Config,Platform,us-east,40,4,0,78
Discovery,Platform,eu-west,32,4,0,102
Scheduler,Platform,us-east,24,8,1,162
Secrets,Platform,us-west,28,2,0,80
Telemetry,Platform,us-west,47,2,0,75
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

#region @2 Compare worker capacity by site
# Stack ready, draining, and offline counts to see the mix at each site.
$sites = @'
Name,Ready,Draining,Offline
Seattle,122,18,5
Phoenix,83,31,14
Toronto,110,20,7
Dublin,136,25,6
Frankfurt,96,39,19
Mumbai,110,45,14
Singapore,129,18,9
Sydney,90,28,8
'@ | ConvertFrom-Csv

$sites | ForEach-Object {
    [pscustomobject]@{
        Name     = $_.Name
        Ready    = [int]$_.Ready
        Draining = [int]$_.Draining
        Offline  = [int]$_.Offline
    }
} | Out-PSAchart
#endregion
