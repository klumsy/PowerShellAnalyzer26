$public = @(Get-ChildItem -LiteralPath "$PSScriptRoot/Public" -File -Filter '*.ps1' -Recurse)
$private = @(Get-ChildItem -LiteralPath "$PSScriptRoot/Private" -File -Filter '*.ps1')

@($private + $public) | ForEach-Object { . $_.FullName }
Set-Alias Get-FieldReading Get-PSAFieldReading
$public | Select-Object -ExpandProperty BaseName | Export-ModuleMember -Alias Get-FieldReading
