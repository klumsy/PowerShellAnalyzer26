# Run a region in PowerShell Analyzer. The key card captures only while it has focus.

#region @1 Read a key without echoing it
Write-Host 'Press a letter, an arrow, or a function key. Shift+F5 stops.'
$key = $Host.UI.RawUI.ReadKey('IncludeKeyDown,NoEcho')
[pscustomobject]@{
    VirtualKey = $key.VirtualKeyCode
    CharacterCode = [int]$key.Character
    Modifiers = $key.ControlKeyState
    Transition = if ($key.KeyDown) { 'Down' } else { 'Up' }
}
#endregion

#region @2 Wait for the key release
Write-Host 'Press and release a key.'
$key = $Host.UI.RawUI.ReadKey('IncludeKeyUp,NoEcho')
[pscustomobject]@{ VirtualKey = $key.VirtualKeyCode; KeyDown = $key.KeyDown }
#endregion

#region @3 Receive Ctrl+C as input instead of cancelling
Write-Host 'Press Ctrl+C to see its key information. Shift+F5 cancels this wait.'
$key = $Host.UI.RawUI.ReadKey('IncludeKeyDown,AllowCtrlC,NoEcho')
[pscustomobject]@{ VirtualKey = $key.VirtualKeyCode; CharacterCode = [int]$key.Character }
#endregion
