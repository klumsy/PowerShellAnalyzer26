$Public = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Public') -File -Filter '*.ps1' -Recurse)
$Private = @(Get-ChildItem -Path (Join-Path -Path $PSScriptRoot -ChildPath 'Private/*.ps1') -ErrorAction SilentlyContinue)

foreach ($commandFile in @($Private + $Public)) {
    . $commandFile.FullName
}

Set-Alias Get-PSASignal Get-PSASignalReading
Export-ModuleMember -Function $Public.BaseName -Alias Get-PSASignal
