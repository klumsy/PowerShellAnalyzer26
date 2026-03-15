function Invoke-Outer {
    $outerValue = "outer-value"
    Invoke-Inner
}

function Invoke-Inner {
    $innerValue = "inner-value"
    Write-Output $innerValue
}

Invoke-Outer
