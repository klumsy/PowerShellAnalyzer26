$rows = Get-Process |
    Sort-Object CPU -Descending |
    Select-Object -First 10 Name, Id, CPU, WS

$rows | Out-PSAhtml -Title "Top Processes"
