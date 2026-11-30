function Get-PsaBoundaryMode {
    param([Parameter(Position = 0)][ValidateSet('Warm', 'Cold')][string]$Mode)
    $Mode
}

function Get-PsaBoundaryTarget {
    param([Parameter(Position = 0)][string]$Target)
    $Target
}

Register-ArgumentCompleter -CommandName Get-PsaBoundaryTarget -ParameterName Target -ScriptBlock {
    param($commandName, $parameterName, [string]$wordToComplete)

    foreach ($value in 'ZuluFixture', 'AlphaFixture') {
        if ($value.StartsWith($wordToComplete, [StringComparison]::OrdinalIgnoreCase)) {
            [System.Management.Automation.CompletionResult]::new($value, $value, 'ParameterValue', "Fixture target: $value")
        }
    }
}

Export-ModuleMember -Function Get-PsaBoundaryMode, Get-PsaBoundaryTarget
