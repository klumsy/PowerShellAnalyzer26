# Before running, press Ctrl+Space after Rel in the quoted property.
# IntelliSense reads the saved workspace CSV header without importing its rows.
#region @1 Coastal relay survey
Import-Csv -LiteralPath "$PSScriptRoot/RelayCsv/readings.csv" |
    Where-Object -Property State -eq Ready |
    Select-Object -Property Zone,'Relay''s ID',SignalDb
#endregion
