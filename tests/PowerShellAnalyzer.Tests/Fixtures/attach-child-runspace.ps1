param($AttachGate, $TailGate, $ConsoleGate)

function Invoke-AttachChildProbe {
    $childValue = 41
    $AttachGate.Enter()
    $childValue++
    $TailGate.Enter()
    'child-tail'
}

Invoke-AttachChildProbe
