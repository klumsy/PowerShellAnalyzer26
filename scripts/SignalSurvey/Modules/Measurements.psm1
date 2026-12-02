$Public = @(Get-ChildItem -LiteralPath "$PSScriptRoot/Public" -File -Filter '*.ps1' -Recurse)
$Private = @(Get-ChildItem -Path "$PSScriptRoot/Private/*.ps1" -ErrorAction SilentlyContinue)

foreach ($commandFile in @($Private + $Public)) {
    . $commandFile.FullName
}

Set-Alias Get-PSASignal Get-PSASignalReading
Export-ModuleMember -Function $Public.BaseName -Alias Get-PSASignal
