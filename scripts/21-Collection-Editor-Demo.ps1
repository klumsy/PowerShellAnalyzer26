#region @1 Shared station readings
# In Properties, select North Ridge and open Edit Items on Readings.
# Move 9 above 7 and edit it to 10. Try Cancel, then repeat and Apply.
# South Ridge still has the original values because only North Ridge was edited.
$sharedStationReadings = [int[]](4, 7, 9)

$northRidge = [pscustomobject]@{
    Name = 'North Ridge'
    Status = 'Draft'
    Readings = $sharedStationReadings
}
$southRidge = [pscustomobject]@{
    Name = 'South Ridge'
    Status = 'Reference'
    Readings = $sharedStationReadings
}

$northRidge
$southRidge
#endregion
