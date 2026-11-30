function Invoke-CollectReading {
    param([int]$Sample)

    $reading = [pscustomobject]@{
        Station = 'North Ridge'
        Sample = $Sample
        Status = 'Nominal'
    }
    $reading
}

Invoke-CollectReading -Sample 42
'Collection complete'
