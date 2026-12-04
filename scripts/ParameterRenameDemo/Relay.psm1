function Get-RelayStatus {
    [CmdletBinding()]
    param(
        [Alias('Delay')]
        [int] $Timeout,
        [string] $Station
    )

    [pscustomobject]@{
        Station = $Station
        Budget = "${Timeout}s"
        ExplicitBudget = $PSBoundParameters.ContainsKey('Timeout')
    }
}

Export-ModuleMember -Function Get-RelayStatus
