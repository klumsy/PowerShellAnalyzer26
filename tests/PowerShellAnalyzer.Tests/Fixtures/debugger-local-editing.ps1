function Invoke-EditLeaf {
    $count = 7
    $label = 'original'
    $sequence = @(1, 2)
    Set-Variable -Name readOnlyValue -Value 9 -Option ReadOnly
    [int]$typedValue = 33
    # The tests stop before reading these values.
    $count
    $label
}

function Invoke-EditCaller {
    $count = 100
    Invoke-EditLeaf
    $count
}

Invoke-EditCaller
