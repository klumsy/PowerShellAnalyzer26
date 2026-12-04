# Results Explorer demo script
# Use region hotkeys to populate the Results Explorer with grouped and hierarchical data.

#region @1 Grouped By Type
# Expand two groups. Use Shift+click for a range or Cmd/Ctrl+click for
# individual outputs, then Cmd/Ctrl+C to copy without including headings.
$repoRoot = Get-Item .
$topFolders = Get-ChildItem . -Directory | Select-Object -First 2
$topFiles = Get-ChildItem . -File | Select-Object -First 3

@(
    $repoRoot
    $topFolders
    $topFiles
    "build-complete"
    42
    [pscustomobject]@{
        Name = 'alpha'
        Status = 'Ready'
        Count = 2
        Tags = @('ops', 'core')
    }
    [pscustomobject]@{
        Name = 'beta'
        Status = 'Blocked'
        Count = 5
        Tags = @('api')
        Meta = [ordered]@{
            Owner = 'Avery'
            Priority = 2
        }
    }
)
#endregion

#region @2 Nested Custom Objects
# After running this region, use File > Save Results Snapshot and reopen it
# in a read-only viewer. Expand Meta and Services even if they were collapsed here.
@(
    [pscustomobject]@{
        Name = 'server01'
        Environment = 'Dev'
        Ports = @(80, 443, 8080)
        Meta = [ordered]@{
            Owner = [pscustomobject]@{
                Name = 'Avery'
                Team = 'Platform'
            }
            Roles = @('Web', 'Api')
        }
        Services = @(
            [pscustomobject]@{ Name = 'App'; State = 'Running'; Threads = 18 }
            [pscustomobject]@{ Name = 'Cache'; State = 'Stopped'; Threads = 0 }
        )
    }
    [pscustomobject]@{
        Name = 'server02'
        Environment = 'Prod'
        Ports = @(22, 5985)
        Meta = [ordered]@{
            Owner = [pscustomobject]@{
                Name = 'Ops'
                Team = 'SRE'
            }
            Roles = @('Worker')
        }
        Services = @(
            [pscustomobject]@{ Name = 'Jobs'; State = 'Running'; Threads = 6 }
        )
    }
)
#endregion

#region @3 Hashtable And Collection Shapes
@(
    [ordered]@{
        Cluster = 'blue'
        Members = @('server01', 'server02')
        Checks = [ordered]@{
            Ping = $true
            Disk = $false
            Cpu = $true
        }
    }
    [ordered]@{
        Cluster = 'green'
        Members = @('server03')
        Checks = [ordered]@{
            Ping = $true
            Disk = $true
            Cpu = $true
        }
    }
    ,@(
        [pscustomobject]@{ Key = 'one'; Value = 1 }
        [pscustomobject]@{ Key = 'two'; Value = 2 }
        [pscustomobject]@{ Key = 'three'; Value = 3 }
    )
)
#endregion

#region @4 Dictionary Keys And List Indexes
# In Hierarchy, expand the root, then expand its key "0" and the list index 0.
[ordered]@{
    '0' = @(
        [ordered]@{ Mode = 'Canary'; Online = $true; Health = 98 }
        [ordered]@{ Mode = 'Stable'; Online = $true; Health = 100 }
    )
    Fleet = 'West Ridge'
    Generation = 42
}
#endregion

#region @5 Browse A Large Branch
# Expand this dictionary in Hierarchy and use Load more to browse past the first 24 keys.
$services = [ordered]@{}
foreach ($number in 1..58) {
    $services[('node-{0:D2}' -f $number)] = [pscustomobject]@{
        Region  = @('North', 'West', 'Central')[($number - 1) % 3]
        Online  = $number % 7 -ne 0
        Latency = 18 + ($number * 11) % 57
    }
}
$services
#endregion

#region @6 Edit Named Values
# In Results Explorer > Hierarchy, expand Harbor desk and right-click Routes.
# Choose Edit Collection Items, change a value, and apply. Expand both Routes
# branches to see that Shared reference still has the original values.
$routes = [ordered]@{
    'North pier'     = $true
    "O'Brien gate"   = 38
    'South terminal' = 'Inbound'
}
[pscustomobject]@{ Station = 'Harbor desk'; Routes = $routes }
[pscustomobject]@{ Station = 'Shared reference'; Routes = $routes }
#endregion

#region @7 Return To The Exact Output
# Group by Region and Kind. The North relay is emitted twice.
# In Hierarchy, expand index 2 and its Details map. Right-click the State row
# and choose Reveal in Grouped Results. It selects the second North relay.
$relay = [pscustomobject]@{
    Region  = 'North'
    Kind    = 'Sensor'
    Station = 'North relay'
    Details = [ordered]@{ State = 'Ready'; Reading = 24 }
}
$relay
[pscustomobject]@{ Region = 'South'; Kind = 'Sensor'; Station = 'South dock'; Details = [ordered]@{ State = 'Idle' } }
$relay
[pscustomobject]@{ Region = 'North'; Kind = 'Router'; Station = 'North gate'; Details = [ordered]@{ State = 'Open' } }
#endregion

#region @8 Summarize Captured Groups
# Group by Zone, then add Team under Group keys. Filter results on Ready.
# File > Summarize Grouped Results includes collapsed groups. Try the Watts
# measure, Incidents, and Count only. Right-click a group to summarize just it.
[pscustomobject]@{ Station = 'North beacon'; Zone = 'North'; Team = 'Ops'; Status = 'Ready'; Watts = [decimal]10.25; Incidents = 1 }
[pscustomobject]@{ Station = 'North lantern'; Zone = 'North'; Team = 'Ops'; Status = 'Ready'; Watts = [decimal]20.75; Incidents = 2 }
[pscustomobject]@{ Station = 'Bench 1'; Zone = 'North'; Team = 'Lab'; Status = 'Ready'; Watts = 'Not reported'; Incidents = 3 }
[pscustomobject]@{ Station = 'South pier'; Zone = 'South'; Team = 'Ops'; Status = 'Ready'; Watts = [decimal]45.5; Incidents = 0 }
[pscustomobject]@{ Station = 'South crane'; Zone = 'South'; Team = 'Ops'; Status = 'Ready'; Watts = [decimal]12.5; Incidents = 1 }
[pscustomobject]@{ Station = 'Old pier'; Zone = 'South'; Team = 'Ops'; Status = 'Archived'; Watts = [decimal]89; Incidents = 9 }
#endregion

#region @9 Rank Captured Groups
# Results Explorer: group by Zone and choose Group keys > Group order.
# Pick Sum of a column, Watts, Highest first. Coastal starts first; filter on
# Live to put Harbor first. The text value in Unscored does not count as a number.
[pscustomobject]@{ Zone = 'Coastal'; Station = 'Alder Bay'; Watts = 22; State = 'Live' }
[pscustomobject]@{ Zone = 'Coastal'; Station = 'Bower Point'; Watts = 80; State = 'Retired' }
[pscustomobject]@{ Zone = 'Harbor'; Station = 'Shipyard'; Watts = 41; State = 'Live' }
[pscustomobject]@{ Zone = 'Harbor'; Station = 'North Pier'; Watts = 30; State = 'Live' }
[pscustomobject]@{ Zone = 'Inland'; Station = 'Helm Ridge'; Watts = 12; State = 'Live' }
[pscustomobject]@{ Zone = 'Unscored'; Station = 'Legacy Dock'; Watts = '950'; State = 'Live' }
#endregion
