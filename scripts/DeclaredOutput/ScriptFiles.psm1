function Get-PsaExampleScript {
    [OutputType([System.IO.FileInfo])]
    param()

    Get-Item -LiteralPath (Join-Path $PSScriptRoot 'ScriptFiles.psm1')
}

Export-ModuleMember -Function Get-PsaExampleScript
