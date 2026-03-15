$series = @(
    [pscustomobject]@{ Month = "Jan"; Revenue = 142; Tickets = 22 }
    [pscustomobject]@{ Month = "Feb"; Revenue = 155; Tickets = 17 }
    [pscustomobject]@{ Month = "Mar"; Revenue = 171; Tickets = 13 }
    [pscustomobject]@{ Month = "Apr"; Revenue = 168; Tickets = 15 }
    [pscustomobject]@{ Month = "May"; Revenue = 182; Tickets = 10 }
    [pscustomobject]@{ Month = "Jun"; Revenue = 196; Tickets = 8 }
)

$series | Select-Object Month, Revenue | Out-PSAchart
