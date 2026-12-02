foreach ($commandFile in Get-ChildItem -LiteralPath "$PSScriptRoot/Public" -File -Filter '*.ps1' -Recurse) {
    . $commandFile.FullName
}

Set-Alias Get-PSASignal Get-PSASignalReading
Export-ModuleMember -Function Get-PSASignalReading -Alias Get-PSASignal
