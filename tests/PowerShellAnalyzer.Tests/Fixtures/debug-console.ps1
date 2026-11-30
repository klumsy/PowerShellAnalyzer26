function Invoke-DebugConsoleNested {
    'nested-output'
}

function Invoke-DebugConsoleLeaf {
    $sharedValue = 'leaf-value'
    Invoke-DebugConsoleNested
    'leaf-tail'
}

function Invoke-DebugConsoleCaller {
    $sharedValue = 'caller-value'
    Invoke-DebugConsoleLeaf
    'caller-tail'
}

'before'
Invoke-DebugConsoleCaller
'after'
