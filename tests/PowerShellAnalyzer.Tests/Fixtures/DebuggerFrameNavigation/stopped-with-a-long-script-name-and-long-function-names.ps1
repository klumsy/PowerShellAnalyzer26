function Invoke-LongNamedLeafForTheNarrowDebuggerInspector {
    $aaaLongLocalNameForTheNarrowDebuggerInspector = ('0123456789' * 16) + "`nvalue tail"
    $aaaLongLocalNameForTheNarrowDebuggerInspector
}

function Invoke-LongNamedCallerForTheNarrowDebuggerInspector {
    $a = 'short'
    $aaaLongLocalNameForTheNarrowDebuggerInspector = ('abcdefghij' * 16) + "`ncaller value tail"
    Invoke-LongNamedLeafForTheNarrowDebuggerInspector
}

Invoke-LongNamedCallerForTheNarrowDebuggerInspector
