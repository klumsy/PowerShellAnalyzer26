$rows = @(
    [pscustomobject]@{ Name = "alpha"; Category = "Build";   Owner = "Platform"; Status = "Healthy"; Priority = 1; Score = 98.4; Region = "us-west"; Queue = 11 }
    [pscustomobject]@{ Name = "beta";  Category = "Build";   Owner = "Platform"; Status = "Healthy"; Priority = 2; Score = 91.2; Region = "us-east"; Queue =  7 }
    [pscustomobject]@{ Name = "gamma"; Category = "Runtime"; Owner = "Core";     Status = "Warning"; Priority = 1; Score = 78.9; Region = "eu-west"; Queue = 19 }
    [pscustomobject]@{ Name = "delta"; Category = "Runtime"; Owner = "Core";     Status = "Blocked"; Priority = 3; Score = 62.5; Region = "us-west"; Queue = 23 }
    [pscustomobject]@{ Name = "omega"; Category = "UX";      Owner = "Product";  Status = "Healthy"; Priority = 2; Score = 88.7; Region = "us-west"; Queue =  5 }
)

$rows | Sort-Object Category, Status, Name
