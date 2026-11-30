function Invoke-PipelineProbe {
    param([Parameter(ValueFromPipeline)][int]$InputValue)
    begin {
        $scopeProbe = 100
        $scopeProbe++ # stop
    }
    process {
        $scopeProbe += 10
        $scopeProbe++ # stop
    }
    end {
        $scopeProbe += 100
        $scopeProbe++ # stop
    }
}
1, 2 | Invoke-PipelineProbe
1, 2 | ForEach-Object {
    $scopeProbe = $_
    $null = $scopeProbe # stop
}
