function Get-PSADispatchPlan {
    [CmdletBinding()]
    param(
        [ValidateSet('North Harbor', 'North Ridge', 'South Bay')]
        [string] $Region,

        [ValidateSet('Routine', 'Express')]
        [string] $Priority
    )

    [pscustomobject] @{
        Region   = $Region
        Priority = $Priority
        Window   = if ($Priority -eq 'Express') { '15 minutes' } else { '45 minutes' }
    }
}

Set-Alias Get-PSARoute Get-PSADispatchPlan
Export-ModuleMember -Function Get-PSADispatchPlan -Alias Get-PSARoute
