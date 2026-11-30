$callerValue = 'caller-scope'

& (Join-Path $PSScriptRoot 'leaf.ps1')
'caller-finished'
