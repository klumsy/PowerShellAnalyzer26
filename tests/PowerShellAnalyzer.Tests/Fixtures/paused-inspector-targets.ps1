[pscustomobject]@{ Caption = 'Captured output' }

function Invoke-InspectorLeaf {
    $activeRecord = [pscustomobject]@{ Status = 'Active frame'; Count = 42 }
    $otherRecord = [pscustomobject]@{ Other = 'Second active object' }
    $null = $activeRecord
}

function Invoke-InspectorCaller {
    $callerRecord = [pscustomobject]@{ Owner = 'Caller frame'; Site = 'North Ridge' }
    Invoke-InspectorLeaf
}

Invoke-InspectorCaller
