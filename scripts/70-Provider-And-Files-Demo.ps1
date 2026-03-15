Get-ChildItem -Path $PSScriptRoot |
    Select-Object Name, Length, LastWriteTime, Extension, FullName
