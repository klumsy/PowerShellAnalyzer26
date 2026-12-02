param($AttachGate, $TailGate, $ConsoleGate)

function Invoke-AttachChildProbe {
    $childValue = 41; $childSnapshot = @{ Station = 'North'; Values = @(41, 42) }
    $AttachGate.Enter()
    $childValue++
    $TailGate.Enter()
    'child-tail'
}

$childSnapshot = @{ Station = 'Control' }; Invoke-AttachChildProbe
