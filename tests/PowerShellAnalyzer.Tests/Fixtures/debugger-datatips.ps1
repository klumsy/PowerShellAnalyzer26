$shared = 'outer'
function Invoke-DataTipFixture {
    $shared = 'inner'
    $aTrap = [PowerShellAnalyzer.Tests.DebuggerDataTipTrap]::new()
    $items = @(1, 2)
    $nil = $null
    $number = 42
    $null = 0
    if ($false) {
        $Shared; ${number}; $nil; $aTrap; $items
        "$Shared"; '$Shared'; "`$Shared" # $Shared
        $global:Shared; $local:shared; $script:shared; $private:shared; $env:Shared; $using:shared; $variable:shared
        $aTrap.ThrowingProperty; $items[$number]; $items.($Shared)
        $missing; Write-Output @items
        & { $Shared }
    }
}
function Get-Variable { throw 'The debugger must use the built-in command.' }
Invoke-DataTipFixture
$shared
