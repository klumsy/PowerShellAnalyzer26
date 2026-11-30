$scopeProbe = 99
function Invoke-DotCaller {
    $scopeProbe = 1
    & { $scopeProbe = 2; $null = $scopeProbe } # stop
    . {
        $scopeProbe = 3
        $scopeProbe++ # stop
    }
    $scopeProbe++ # stop
}
Invoke-DotCaller

function Invoke-ModuleCaller {
    $scopeProbe = 900
    Invoke-ModuleCallee
    $scopeProbe++ # stop
}
$null = New-Module {
    $scopeProbe = 800
    function Invoke-ModuleCallee {
        $scopeProbe = 200
        $scopeProbe++ # stop
        $scopeProbe++ # stop
    }
} | Import-Module
Invoke-ModuleCaller
