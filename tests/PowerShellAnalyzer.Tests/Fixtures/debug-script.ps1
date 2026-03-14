param(
    [string]$Name = "Debugger"
)

$greeting = "hello-$Name"
Write-Output "pre-break"
Write-Output $greeting
Write-Output "post-break"
