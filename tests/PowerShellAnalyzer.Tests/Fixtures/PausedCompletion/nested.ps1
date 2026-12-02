function Invoke-PausedCompletionLeaf($kind) {
    $psaPausedValue = if ($kind -eq 'first') { [pscustomobject]@{ InnerFirst = 1 } } else { [pscustomobject]@{ InnerSecond = 2 } }
    $psaPausedLocalMarker = $kind
    $null = $kind
}

function Invoke-PausedCompletionCaller {
    $psaPausedValue = [pscustomobject]@{ InnerCaller = 3 }
    $psaPausedCallerMap = @{ 'Caller Key' = 3 }
    Invoke-PausedCompletionLeaf 'first'
    Invoke-PausedCompletionLeaf 'second'
}

Invoke-PausedCompletionCaller
$global:psaPausedDraftRan -eq $true
