function Get-SampleModuleResult {
    [CmdletBinding()]
    param(
        [Parameter()]
        [string]$Name = "ModuleUser"
    )

    Write-Verbose "Building module result for $Name" -Verbose

    [pscustomobject]@{
        Source = "SampleModule"
        Name = $Name
        Timestamp = "2026-03-14"
    }
}

Export-ModuleMember -Function Get-SampleModuleResult
