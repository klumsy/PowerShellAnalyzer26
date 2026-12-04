#requires -Version 7.4
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NativeKeyboardReplay.ps1')
. (Join-Path $PSScriptRoot 'NativeWorkspacePickerReplay.ps1')

foreach ($file in @('Test-NativePackage.ps1', 'NativeKeyboardReplay.ps1', 'NativeWorkspacePickerReplay.ps1')) {
    $tokens = $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot $file), [ref]$tokens, [ref]$errors)
    if ($errors.Count -ne 0) { throw "$file did not parse: $errors" }
    if ($file -in 'NativeKeyboardReplay.ps1', 'NativeWorkspacePickerReplay.ps1') {
        $function = if ($file -eq 'NativeKeyboardReplay.ps1') { 'Send-Keyboard' } else { 'Open-NativePicker' }
        $sender = $ast.Find({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $function }, $true)
        $chordParameter = $sender.Parameters | Where-Object { $_.Name.VariablePath.UserPath -in 'Codes', 'Chord' }
        if ($chordParameter.Attributes[0].TypeName.FullName -ne 'System.UInt16[]') {
            throw 'Scan code binding must use the Windows PowerShell 5.1-compatible UInt16 array type.'
        }
    }
}

Add-Type -Path (Join-Path $PSScriptRoot 'NativeWindowsKeyboard.cs') -CompilerOptions '/langversion:5'
$type = [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]
$expectedSize = if ([IntPtr]::Size -eq 8) { 40 } else { 28 }
if ($type::InputSize -ne $expectedSize) { throw "Unexpected native input struct size: $($type::InputSize)" }
$build = $type.GetMethod('BuildChord', [Reflection.BindingFlags]'Static,NonPublic')
[object[]] $arguments = @([System.UInt16[]]@(0x1d, 0xe04d), 2)
$wire = $build.Invoke($null, $arguments)
$events = @($wire | ForEach-Object { "$($_.Type):$($_.Data.Keyboard.VirtualKey):$($_.Data.Keyboard.Scan):$($_.Data.Keyboard.Flags)" })
$chord = '1:0:29:8,1:0:77:9,1:0:77:11,1:0:29:10'
if (($events -join ',') -ne "$chord,$chord") { throw "Unexpected Ctrl+Right wire sequence: $events" }
Write-Host "PASS Win32 INPUT size and scan-code flags, including key-up ordering ($expectedSize bytes)."

$buildRepeat = $type.GetMethod('BuildRepeatedKeyDown', [Reflection.BindingFlags]'Static,NonPublic')
$wire = $buildRepeat.Invoke($null, [object[]]@([UInt16]0x1c, 4))
$events = @($wire | ForEach-Object { "$($_.Type):$($_.Data.Keyboard.VirtualKey):$($_.Data.Keyboard.Scan):$($_.Data.Keyboard.Flags)" })
if (($events -join ',') -ne '1:0:28:8,1:0:28:8,1:0:28:8,1:0:28:8,1:0:28:10') {
    throw "Repeated Enter must inject repeated downs and only one release: $events"
}
Write-Host 'PASS repeated Enter emits no intermediate key-up.'

$temp = [IO.Directory]::CreateTempSubdirectory('psa-windows-keyboard-contract-').FullName
try {
    $scenario = New-NativeKeyboardScenario $temp
    # Exercise the replay setup in a normal session so collisions with automatic variables
    # fail here, before the Windows-only UI Automation and SendInput operations are reached.
    & {
        function Wait-ForDesktop([string] $Stage, [scriptblock] $Probe) {
            if ($Stage -ne 'Find the restored native keyboard fixture') { throw "Unexpected first desktop stage: $Stage" }
            throw [OperationCanceledException]::new('Portable keyboard contract reached the desktop boundary.')
        }
        $report = @{ Stage = ''; Checks = @() }
        try {
            Invoke-NativeKeyboardReplay $scenario $null ([IntPtr]::Zero) 0 $report $temp
            throw 'The replay did not request its first desktop stage.'
        }
        catch [OperationCanceledException] {
            if ($_.Exception.Message -ne 'Portable keyboard contract reached the desktop boundary.' -or
                $report.Stage -ne 'Prepare native keyboard replay' -or $report.InputMethod -notlike 'Win32 SendInput*') { throw }
        }
        Write-Host 'PASS replay setup reaches the first desktop boundary without changing automatic variables.'
    }
    $profile = Join-Path $temp 'Profile'
    Initialize-NativeKeyboardScenario $scenario $profile
    $restored = Get-Content -LiteralPath (Join-Path $profile 'Workspace/session.json') -Raw | ConvertFrom-Json
    if ($restored.version -ne 1 -or $restored.session.activeTab -ne 0 -or $restored.session.tabs.Count -ne 1 -or
        $restored.session.tabs[0].path -cne $scenario.SourcePath -or $restored.session.tabs[0].draft -or
        -not (Test-NativeKeyboardFile $scenario.SourcePath $scenario.Source)) {
        throw 'The isolated workspace fixture is incomplete.'
    }
    [IO.File]::WriteAllText($scenario.SourcePath, $scenario.CompletedSource)
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($scenario.SourcePath, [ref]$tokens, [ref]$errors)
    $regions = @($tokens | Where-Object { $_.Text -match '^#region @[1-9] ' })
    if ($errors.Count -ne 0 -or $regions.Count -ne 9 -or
        @($ast.EndBlock.Statements | Where-Object { $_.Extent.StartLineNumber -eq $scenario.StopLine -and
            $_.Extent.Text -like '*debug-stepped.txt*' }).Count -ne 1 -or
        @($ast.EndBlock.Statements | Where-Object { $_.Extent.StartLineNumber -eq $scenario.StepLine -and
            $_.Extent.Text -like '*debug-finished.txt*' }).Count -ne 1) {
        throw 'The generated source no longer addresses the expected step lines or region list.'
    }

    $info = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $temp
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($arg in @('-NoLogo', '-NoProfile', '-NonInteractive', '-File', $scenario.SourcePath)) { $info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($info)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(15000)) {
            $process.Kill($true)
            throw 'Generated PowerShell fixture timed out.'
        }
        if ($process.ExitCode -ne 0 -or $stderr.GetAwaiter().GetResult() -or $stdout.GetAwaiter().GetResult().Trim() -cne 'bc' -or
            !(Test-NativeKeyboardFile (Join-Path $temp 'execution.txt') 'PQL123456789SX') -or
            !(Test-NativeKeyboardFile (Join-Path $temp 'debug-entered.txt') 'entered') -or
            !(Test-NativeKeyboardFile (Join-Path $temp 'debug-stepped.txt') 'stepped') -or
            !(Test-NativeKeyboardFile (Join-Path $temp 'debug-finished.txt') 'finished') -or
            (Test-Path -LiteralPath (Join-Path $temp 'command-focus.txt'))) {
            throw 'The generated source did not produce the expected isolated witnesses.'
        }
    }
    finally { $process.Dispose() }
    Write-Host 'PASS fixture parsing, nine regions, step locations, and exact sandbox outputs in PowerShell.'

    Push-Location -LiteralPath $temp
    try {
        $replOutput = & ([scriptblock]::Create($scenario.ReplCompletedText))
        if ($replOutput -cne $scenario.ReplReport -or
            -not (Test-NativeKeyboardFile (Join-Path $temp 'multiline-report.txt') $scenario.ReplReport) -or
            [IO.File]::Exists((Join-Path $temp 'multiline-history.txt'))) {
            throw 'The completed multiline fixture did not produce exactly its report.'
        }
        $null = [scriptblock]::Create($scenario.ReplHistoryQuery)
    }
    finally { Pop-Location }
    Write-Host 'PASS multiline REPL fixture and exact line-ending witness.'

    $pickerRoot = [IO.Directory]::CreateDirectory((Join-Path $temp 'Pickers')).FullName
    $pickerProfile = Join-Path $pickerRoot 'Profile'
    $picker = New-NativeWorkspacePickerScenario $pickerRoot $pickerProfile
    $restored = Get-Content -LiteralPath (Join-Path $pickerProfile 'Workspace/session.json') -Raw | ConvertFrom-Json
    if ($restored.session.folder -cne $picker.OriginalFolder -or $restored.session.tabs[0].path -cne $picker.Source -or
        !(Test-NativePickerBytes $picker.Source $picker.OriginalBytes) -or (Test-NativePickerBytes $picker.Source $picker.SavedBytes) -or
        [IO.File]::Exists($picker.Copy) -or ![IO.File]::Exists($picker.Incoming) -or $picker.SavedBytes[0] -ne 255 -or $picker.SavedBytes[1] -ne 254) {
        throw 'The native picker fixture does not distinguish the original file, saved copy, and incoming source.'
    }
    [IO.File]::WriteAllBytes($picker.Copy, $picker.SavedBytes)
    if (!(Test-NativePickerBytes $picker.Copy $picker.SavedBytes) -or
        [IO.File]::ReadAllText($picker.Copy) -cne "# revised caf$([char]0x00e9)") {
        throw 'The picker witness did not round-trip the expected UTF-16 copy.'
    }
    Write-Host 'PASS isolated picker fixture and original/copy byte witnesses.'

    $checkpoint = @{
        session = @{
            folder = $picker.TargetFolder
            activeTab = 1
            tabs = @(@{ path = $picker.Copy }, @{ path = $picker.Incoming })
        }
    }
    $report = @{}
    [IO.File]::WriteAllText($picker.SessionPath, ($checkpoint | ConvertTo-Json -Depth 6))
    Confirm-NativePickerWorkspace $picker $report
    if ($report.CheckpointPaths.Count -ne 2) { throw 'The checkpoint did not report both file paths.' }
    $checkpoint.session.tabs[0].path = $picker.Source
    [IO.File]::WriteAllText($picker.SessionPath, ($checkpoint | ConvertTo-Json -Depth 6))
    $rejected = $false
    try { Confirm-NativePickerWorkspace $picker @{} }
    catch {
        if ($_.Exception.Message -cne 'The closed workbench did not checkpoint the exact saved and opened paths.') { throw }
        $rejected = $true
    }
    if (!$rejected) { throw 'The workspace checkpoint accepted a wrong saved path.' }
    Write-Host 'PASS full-path and active-tab checkpoint witnesses reject a wrong saved path.'
}
finally { Remove-Item -LiteralPath $temp -Recurse -Force }
