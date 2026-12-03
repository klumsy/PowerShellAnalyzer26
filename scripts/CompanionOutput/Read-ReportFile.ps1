[OutputType([System.IO.FileInfo])]
param()

[System.IO.FileInfo]::new($PSCommandPath)
