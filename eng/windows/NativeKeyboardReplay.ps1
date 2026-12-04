function New-NativeKeyboardScenario([string] $Directory) {
    $name = 'NativeKeyboard.ps1'
    $path = Join-Path $Directory $name
    function Append-Witness([string] $Value) {
        "[IO.File]::AppendAllText([IO.Path]::Combine((Get-Location).ProviderPath,'execution.txt'), '$Value')"
    }
    function Write-Witness([string] $File, [string] $Value) {
        "[IO.File]::WriteAllText([IO.Path]::Combine((Get-Location).ProviderPath,'$File'), '$Value')"
    }
    $source = @(
        (Append-Witness 'P'), (Append-Witness 'Q'), '', (Append-Witness 'L'), '',
        (Write-Witness 'debug-entered.txt' 'entered'),
        (Write-Witness 'debug-stepped.txt' 'stepped'),
        (Write-Witness 'debug-finished.txt' 'finished'),
        ''
    )
    for ($number = 1; $number -le 9; $number++) {
        $source += @("#region @$number Replay $number", (Append-Witness ([string]$number)), '#endregion', '')
    }
    $selection = Append-Witness 'S'
    $tail = ' (1) | Out-String # preserve this suffix'
    $source += @("$selection; $(Append-Witness 'X')", '', "('abc').Su$tail")
    $newline = [Environment]::NewLine
    $completed = $source.Clone()
    $completed[-1] = "('abc').Substring(1) | Out-String # preserve this suffix"
    $replLines = @(
        '$replReport = @''',
        'North relay ready',
        'South relay staged',
        "'@",
        'Write-Out $replReport',
        '[IO.File]::AppendAllText([IO.Path]::Combine((Get-Location).ProviderPath,''multiline-report.txt''), $replReport)'
    )
    $reviewedLines = $replLines.Clone()
    $reviewedLines[1] += ' (reviewed)'
    $replCompleted = $reviewedLines.Clone()
    $replCompleted[4] = 'Write-Output $replReport'
    @{
        FileName = $name
        SourcePath = $path
        Source = $source -join $newline
        CompletedSource = $completed -join $newline
        CompletionTail = $tail
        Selection = $selection
        Command = Write-Witness 'command-focus.txt' 'command bar'
        ReplLines = $replLines
        ReplReviewedText = $reviewedLines -join $newline
        ReplCompletedText = $replCompleted -join $newline
        ReplReport = $replCompleted[1..2] -join $newline
        ReplHistoryQuery = '[IO.File]::WriteAllText([IO.Path]::Combine((Get-Location).ProviderPath,''multiline-history.txt''), (Get-History -Count 1).CommandLine)'
        Directory = $Directory
        StopLine = 7
        StepLine = 8
        ProofNames = @('execution.txt', 'command-focus.txt', 'multiline-report.txt', 'multiline-history.txt',
            'debug-entered.txt', 'debug-stepped.txt', 'debug-finished.txt')
    }
}

function Initialize-NativeKeyboardScenario($Scenario, [string] $ProfileRoot) {
    [IO.File]::WriteAllText($Scenario.SourcePath, $Scenario.Source)
    $directory = [IO.Directory]::CreateDirectory((Join-Path $ProfileRoot 'Workspace')).FullName
    $workspace = @{
        version = 1
        session = @{
            folder = $null
            explorerVisible = $false
            tabs = @(@{
                title = $Scenario.FileName
                path = $Scenario.SourcePath
                caret = 0
                draft = $null
                savedTextHash = $null
            })
            activeTab = 0
        }
    }
    [IO.File]::WriteAllText((Join-Path $directory 'session.json'), ($workspace | ConvertTo-Json -Depth 6 -Compress))
}

function Test-NativeKeyboardFile([string] $Path, [string] $Expected) {
    if (![IO.File]::Exists($Path)) { return $false }
    try { return [string]::Equals([IO.File]::ReadAllText($Path), $Expected, [StringComparison]::Ordinal) }
    catch [IO.IOException] { return $false }
}

function Save-NativeKeyboardFrame($Window, [IntPtr] $Handle, [int] $ProcessId, [string] $Path, [switch] $PhysicalPixels) {
    if (-not [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]::IsForeground($Handle, $ProcessId)) { return }
    $prior = [IntPtr]::Zero
    try {
        if ($PhysicalPixels) { $prior = [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]::UsePhysicalScreenCoordinates() }
        $bounds = $Window.Current.BoundingRectangle
        if ($bounds.Width -lt 50 -or $bounds.Height -lt 50 -or $bounds.Width -gt 4096 -or $bounds.Height -gt 4096) { return }
        $bitmap = [Drawing.Bitmap]::new([int]$bounds.Width, [int]$bounds.Height)
        try {
            $graphics = [Drawing.Graphics]::FromImage($bitmap)
            try { $graphics.CopyFromScreen([int]$bounds.Left, [int]$bounds.Top, 0, 0, $bitmap.Size) }
            finally { $graphics.Dispose() }
            $bitmap.Save($Path, [Drawing.Imaging.ImageFormat]::Png)
        }
        finally { $bitmap.Dispose() }
    }
    catch {
        Write-Warning "Could not capture the published workbench frame: $_"
    }
    finally {
        if ($PhysicalPixels) { [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]::RestoreScreenCoordinates($prior) }
    }
}

function Copy-NativeKeyboardEvidence($Scenario, [string] $ReportDirectory) {
    foreach ($file in @($Scenario.FileName) + $Scenario.ProofNames) {
        $path = Join-Path $Scenario.Directory $file
        if ([IO.File]::Exists($path)) { [IO.File]::Copy($path, (Join-Path $ReportDirectory $file), $true) }
    }
}

function Invoke-NativeKeyboardReplay($Scenario, $Window, [IntPtr] $Handle, [int] $ProcessId, $Report, [string] $ReportDirectory,
    [switch] $SkipDebuggerStages) {
    $Report.Stage = 'Prepare native keyboard replay'
    # Set-1 scan codes. E0-prefixed arrows and navigation keys preserve the extended flag.
    $ctrl = 0x1d
    $shift = 0x2a
    $end = 0xe04f
    $homeKey = 0xe047
    $down = 0xe050
    $up = 0xe048
    $left = 0xe04b
    $right = 0xe04d
    $enter = 0x1c
    $editor = 0x12
    $proof = Join-Path $Scenario.Directory 'execution.txt'
    $commandProof = Join-Path $Scenario.Directory 'command-focus.txt'
    $entered = Join-Path $Scenario.Directory 'debug-entered.txt'
    $stepped = Join-Path $Scenario.Directory 'debug-stepped.txt'
    $finished = Join-Path $Scenario.Directory 'debug-finished.txt'
    $Report['InputMethod'] = 'Win32 SendInput (keyboard scan codes; Unicode for command text)'
    $Report['Checks'] = [Collections.Generic.List[string]]::new()

    function Send-Keyboard([System.UInt16[]] $Codes, [int] $Repeat = 1) {
        [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]::Chord($Handle, $ProcessId, $Codes, $Repeat)
        Start-Sleep -Milliseconds 65
    }
    function Add-KeyboardPass([string] $Check) {
        $Report.Checks.Add($Check)
        Write-Host "PASS $Check"
    }
    function Wait-KeyboardIdle {
        $null = Wait-ForDesktop 'Wait for the runspace to become idle between keystrokes' {
            $element = Find-Element $Window 'PsaConsoleRun'
            $status = Get-KeyboardAutomationName 'PsaDebuggerStatus'
            if ($element -and $element.Current.IsEnabled -and $status -eq 'Debugger idle.') { $element }
        }
    }
    function Get-KeyboardAutomationName([string] $Id) {
        $element = Find-Element $Window $Id
        if ($element) { return $element.Current.Name }
        return ''
    }
    function Test-ReplDraft([string] $Expected) {
        $box = Find-Element $Window 'PsaConsoleInput'
        if (-not $box) { return $false }
        $pattern = $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        return [string]::Equals($pattern.Current.Value, $Expected, [StringComparison]::Ordinal)
    }
    function Replay-MultilineReplDraft {
        $reportFile = Join-Path $Scenario.Directory 'multiline-report.txt'
        $historyFile = Join-Path $Scenario.Directory 'multiline-history.txt'
        $box = Find-Element $Window 'PsaConsoleInput'
        $compactHeight = $box.Current.BoundingRectangle.Height
        if ($compactHeight -le 0 -or -not (Test-ReplDraft '')) { throw 'The compact REPL was not ready.' }

        $Report.Stage = 'Compose multiline REPL input by native keyboard'
        for ($i = 0; $i -lt $Scenario.ReplLines.Count; $i++) {
            if ($i -gt 0) { Send-Keyboard @($shift, $enter) }
            [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]::TypeText($Handle, $ProcessId, $Scenario.ReplLines[$i])
            $prefix = $Scenario.ReplLines[0..$i] -join [Environment]::NewLine
            $null = Wait-ForDesktop "Observe unsubmitted REPL line $($i + 1)" { Test-ReplDraft $prefix }
            if ([IO.File]::Exists($reportFile)) { throw 'Multiline composition submitted the draft.' }
        }
        $expandedHeight = (Find-Element $Window 'PsaConsoleInput').Current.BoundingRectangle.Height
        if ($expandedHeight -lt 2 * $compactHeight -or $expandedHeight -gt 5 * $compactHeight) {
            throw "Unexpected command input height: $compactHeight -> $expandedHeight."
        }
        $Report['CommandHeightBefore'] = $compactHeight
        $Report['CommandHeightExpanded'] = $expandedHeight

        Send-Keyboard @(0x01)
        Send-Keyboard @($ctrl, $homeKey)
        Send-Keyboard @($down)
        Send-Keyboard @($end)
        [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]::TypeText($Handle, $ProcessId, ' (reviewed)')
        $null = Wait-ForDesktop 'Down and End target the intended interior line' { Test-ReplDraft $Scenario.ReplReviewedText }

        Send-Keyboard @(0x01)
        Send-Keyboard @($ctrl, $homeKey)
        Send-Keyboard @($down) 4
        Send-Keyboard @($right) ('Write-Out'.Length)
        Send-Keyboard @(0x01) # Escape retires any previous suggestion.
        Send-Keyboard @($ctrl, 0x39)
        $null = Wait-ForDesktop 'Observe the interior REPL completion card' {
            $details = Find-Element $Window 'PsaCompletionDetails'
            $details -and -not $details.Current.IsOffscreen
        }
        Save-NativeKeyboardFrame $Window $Handle $ProcessId (Join-Path $ReportDirectory 'native-multiline-completion.png')
        Send-Keyboard @(0x0f)
        $null = Wait-ForDesktop 'Tab updates only the selected token in the multiline draft' { Test-ReplDraft $Scenario.ReplCompletedText }
        if ([IO.File]::Exists($reportFile)) { throw 'Completion submitted the draft.' }

        Send-Keyboard @($enter)
        $null = Wait-ForDesktop 'Enter executes exactly one complete here-string draft' { Test-NativeKeyboardFile $reportFile $Scenario.ReplReport }
        Wait-KeyboardIdle
        $null = Wait-ForDesktop 'The command input returns to its compact height' {
            (Test-ReplDraft '') -and [Math]::Abs((Find-Element $Window 'PsaConsoleInput').Current.BoundingRectangle.Height - $compactHeight) -le 2
        }
        Send-Keyboard @($up)
        $null = Wait-ForDesktop 'Up recalls the exact multiline draft' { Test-ReplDraft $Scenario.ReplCompletedText }
        Send-Keyboard @($down)
        $null = Wait-ForDesktop 'Down returns to the empty command input' { Test-ReplDraft '' }

        [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]::TypeText($Handle, $ProcessId, $Scenario.ReplHistoryQuery)
        $null = Wait-ForDesktop 'Observe the unsubmitted engine history probe' { Test-ReplDraft $Scenario.ReplHistoryQuery }
        Send-Keyboard @($enter)
        $null = Wait-ForDesktop 'PowerShell recorded one verbatim multiline history entry' {
            (Test-NativeKeyboardFile $historyFile $Scenario.ReplCompletedText) -and (Test-NativeKeyboardFile $reportFile $Scenario.ReplReport)
        }
        Wait-KeyboardIdle
        Add-KeyboardPass 'Shift+Enter, vertical editing, Ctrl+Space/Tab, submission and history passed in the multiline REPL.'
    }

    $null = Wait-ForDesktop 'Find the restored native keyboard fixture' {
        (Get-KeyboardAutomationName 'PsaDocumentTitle') -like "*$($Scenario.FileName)*"
    }
    Wait-KeyboardIdle
    $null = Wait-ForDesktop 'Activate the owned workbench on the interactive input desktop' {
        [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]::TryActivate($Handle, $ProcessId)
    }

    $Report.Stage = 'Request editor IntelliSense by keyboard'
    Send-Keyboard @($ctrl, $editor)
    Send-Keyboard @($ctrl, $end)
    Send-Keyboard @($left) $Scenario.CompletionTail.Length
    Send-Keyboard @(0x01) # Escape retires any existing suggestion.
    Send-Keyboard @($ctrl, 0x39)
    $null = Wait-ForDesktop 'Observe the editor completion details' {
        $details = Find-Element $Window 'PsaCompletionDetails'
        $details -and -not $details.Current.IsOffscreen
    }
    Save-NativeKeyboardFrame $Window $Handle $ProcessId (Join-Path $ReportDirectory 'native-completion.png')
    Send-Keyboard @(0x0f) # Tab
    Send-Keyboard @($ctrl, 0x1f) # Ctrl+S
    $null = Wait-ForDesktop 'Verify the completed source was saved without altering its suffix' {
        Test-NativeKeyboardFile $Scenario.SourcePath $Scenario.CompletedSource
    }
    Add-KeyboardPass 'Ctrl+E, Ctrl+Space, Tab and Ctrl+S saved exactly the completed editor buffer.'

    Send-Keyboard @($ctrl, $homeKey)
    Send-Keyboard @(0x40) # F6
    $null = Wait-ForDesktop 'F6 executed only the first paragraph' { Test-NativeKeyboardFile $proof 'PQ' }
    Wait-KeyboardIdle
    Send-Keyboard @($ctrl, $homeKey)
    Send-Keyboard @($down) 3
    Send-Keyboard @(0x41) # F7
    $null = Wait-ForDesktop 'F7 executed only the fourth line' { Test-NativeKeyboardFile $proof 'PQL' }
    Wait-KeyboardIdle
    Add-KeyboardPass 'F6 and F7 executed only their expected statements.'

    $expected = 'PQL'
    for ($number = 1; $number -le 9; $number++) {
        $expected += [string]$number
        Send-Keyboard @($ctrl, ($number + 1))
        $null = Wait-ForDesktop "Ctrl+$number executed its region" { Test-NativeKeyboardFile $proof $expected }
        Wait-KeyboardIdle
    }
    Add-KeyboardPass 'Ctrl+1 through Ctrl+9 ran their own regions in order.'

    Send-Keyboard @($ctrl, 0x19) # Ctrl+P
    $null = Wait-ForDesktop 'Ctrl+P focused the runspace command input' {
        $focused = [System.Windows.Automation.AutomationElement]::FocusedElement
        $focused -and $focused.Current.ProcessId -eq $ProcessId -and $focused.Current.AutomationId -eq 'PsaConsoleInput'
    }
    [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]::TypeText($Handle, $ProcessId, $Scenario.Command)
    $null = Wait-ForDesktop 'Verify Windows typed the exact command' {
        $inputBox = Find-Element $Window 'PsaConsoleInput'
        if ($inputBox) {
            $pattern = $inputBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
            $pattern.Current.Value -ceq $Scenario.Command
        }
    }
    Send-Keyboard @($enter)
    $null = Wait-ForDesktop 'Enter ran the command typed in the focused runspace' {
        Test-NativeKeyboardFile $commandProof 'command bar'
    }
    Wait-KeyboardIdle
    Replay-MultilineReplDraft
    Send-Keyboard @($ctrl, $editor)
    Send-Keyboard @($ctrl, $end)
    Send-Keyboard @($up) 2
    Send-Keyboard @($homeKey)
    Send-Keyboard @($shift, $right) $Scenario.Selection.Length
    Send-Keyboard @($ctrl, $enter)
    $null = Wait-ForDesktop 'Ctrl+Enter ran the selection but not the adjacent same-line expression' {
        Test-NativeKeyboardFile $proof ($expected + 'S')
    }
    Wait-KeyboardIdle
    Add-KeyboardPass 'Ctrl+P and Ctrl+E transferred focus; Ctrl+Enter ran only the selected expression.'
    if ($SkipDebuggerStages) { return }

    Send-Keyboard @($ctrl, $homeKey)
    Send-Keyboard @($down) ($Scenario.StopLine - 1)
    Send-Keyboard @(0x43) # F9
    $null = Wait-ForDesktop 'F9 set the intended source breakpoint' {
        (Get-KeyboardAutomationName 'PsaWorkbenchStatus') -eq "Breakpoint set at line $($Scenario.StopLine)."
    }
    Send-Keyboard @(0x3f) # F5
    $null = Wait-ForDesktop 'F5 reached the breakpoint before running its statement' {
        (Test-NativeKeyboardFile $entered 'entered') -and
            (Get-KeyboardAutomationName 'PsaDebuggerStatus') -like "Paused at $($Scenario.FileName):$($Scenario.StopLine):*"
    }
    if ([IO.File]::Exists($stepped) -or [IO.File]::Exists($finished)) { throw 'The script ran past the breakpoint.' }
    Save-NativeKeyboardFrame $Window $Handle $ProcessId (Join-Path $ReportDirectory 'native-breakpoint.png')
    Send-Keyboard @(0x44) # F10
    $null = Wait-ForDesktop 'F10 ran one statement and stopped before the next' {
        (Test-NativeKeyboardFile $stepped 'stepped') -and
            (Get-KeyboardAutomationName 'PsaDebuggerStatus') -like "Paused at $($Scenario.FileName):$($Scenario.StepLine):*"
    }
    if ([IO.File]::Exists($finished)) { throw 'Step Over ran past the next statement.' }
    Save-NativeKeyboardFrame $Window $Handle $ProcessId (Join-Path $ReportDirectory 'native-step-over.png')
    Send-Keyboard @(0x3f)
    $null = Wait-ForDesktop 'F5 continued the script through the final debugger marker' {
        Test-NativeKeyboardFile $finished 'finished'
    }
    Wait-KeyboardIdle
    Add-KeyboardPass 'F9, F5, F10 and F5 set, hit, stepped, and continued a real debugger stop.'
}
