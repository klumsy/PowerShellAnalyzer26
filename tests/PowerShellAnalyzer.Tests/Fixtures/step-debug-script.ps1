function Invoke-Inner {
    Write-Output "inner-start"
    Write-Output "inner-end"
}

Write-Output "before"
Invoke-Inner
Write-Output "after"
