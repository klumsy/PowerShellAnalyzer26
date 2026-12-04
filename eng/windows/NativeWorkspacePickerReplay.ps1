function New-NativeWorkspacePickerScenario([string] $Directory, [string] $ProfileRoot) {
    $root = [IO.Directory]::CreateDirectory((Join-Path $Directory 'Original workspace')).FullName
    $target = [IO.Directory]::CreateDirectory((Join-Path $Directory 'Field reports [north]')).FullName
    $marker = 'Picker fixture [marker]'
    $null = [IO.Directory]::CreateDirectory((Join-Path $target $marker))
    $source = Join-Path $root 'Original [relay].ps1'
    $incoming = Join-Path $target 'Incoming [south].ps1'
    $draft = "# revised caf$([char]0x00e9)"
    $encoding = [Text.UnicodeEncoding]::new($false, $true, $true)
    [IO.File]::WriteAllText($source, "# saved relay`r`n", $encoding)
    [IO.File]::WriteAllText($incoming, "# incoming relay`r`n")
    $profile = [IO.Directory]::CreateDirectory((Join-Path $ProfileRoot 'Workspace')).FullName
    $session = @{
        version = 1
        session = @{
            folder = $root
            explorerVisible = $true
            tabs = @(@{ title = [IO.Path]::GetFileName($source); path = $source; caret = 0; draft = $null; savedTextHash = $null })
            activeTab = 0
        }
    }
    $sessionPath = Join-Path $profile 'session.json'
    [IO.File]::WriteAllText($sessionPath, ($session | ConvertTo-Json -Depth 6 -Compress))
    @{
        OriginalFolder = $root; TargetFolder = $target; FolderMarker = $marker; Source = $source
        Incoming = $incoming; Copy = Join-Path $target 'Saved copy [relay].ps1'; Draft = $draft; SessionPath = $sessionPath
        OriginalBytes = [IO.File]::ReadAllBytes($source)
        SavedBytes = [byte[]]($encoding.GetPreamble() + $encoding.GetBytes($draft))
    }
}

function Test-NativePickerBytes([string] $Path, [byte[]] $Expected) {
    if (![IO.File]::Exists($Path)) { return $false }
    try {
        return [Convert]::ToBase64String([IO.File]::ReadAllBytes($Path)) -ceq [Convert]::ToBase64String($Expected)
    }
    catch [IO.IOException] { return $false }
}

function Confirm-NativePickerWorkspace($Scenario, $Report) {
    $checkpoint = [IO.File]::ReadAllText($Scenario.SessionPath) | ConvertFrom-Json
    $paths = @($checkpoint.session.tabs | ForEach-Object { $_.path })
    if ($checkpoint.session.folder -cne $Scenario.TargetFolder -or $paths.Count -ne 2 -or
        $paths -cnotcontains $Scenario.Copy -or $paths -cnotcontains $Scenario.Incoming -or
        $checkpoint.session.tabs[$checkpoint.session.activeTab].path -cne $Scenario.Incoming) {
        throw 'The closed workbench did not checkpoint the exact saved and opened paths.'
    }
    $Report['CheckpointPaths'] = $paths
}

function Invoke-NativeWorkspacePickerReplay($Scenario, $Window, [IntPtr] $Handle, [int] $ProcessId, $Report, [string] $ReportDirectory) {
    $keyboard = [PowerShellAnalyzer.ReleaseVerification.NativeWindowsKeyboard]
    $control = 0x1d
    $shift = 0x2a
    $Report['InputMethod'] = 'Win32 SendInput, scoped Shell filename edit and readback, and owned dialog buttons'
    $Report['Checks'] = [Collections.Generic.List[string]]::new()
    $Report['FilenameWitnesses'] = [Collections.Generic.List[object]]::new()

    function Get-PickerStatus {
        $status = Find-Element $Window 'PsaWorkbenchStatus'
        if ($status) { return $status.Current.Name }
        return ''
    }

    function Test-PickerTab([string] $Path) {
        $condition = New-IdCondition 'PsaDocumentTitle'
        foreach ($tab in $Window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)) {
            if ($tab.Current.Name.Contains([IO.Path]::GetFileName($Path))) { return $true }
        }
        return $false
    }

    function Test-ExplorerFolder([string] $Path) {
        $item = Find-Element $Window 'ExplorerWorkspacePath'
        if (-not $item) { return $false }
        $Report['LastExplorerFolder'] = $item.Current.HelpText
        return [string]::Equals($item.Current.HelpText, $Path, [StringComparison]::Ordinal)
    }

    function Wait-ForPickerOwner {
        $null = Wait-ForDesktop 'Wait for the test workbench to regain the foreground' {
            $keyboard::TryActivate($Handle, $ProcessId)
        }
    }

    function Open-NativePicker([string] $Title, [System.UInt16[]] $Chord) {
        Wait-ForPickerOwner
        $keyboard::Chord($Handle, $ProcessId, $Chord, 1)
        Wait-ForDesktop "Find the app-owned Windows '$Title' dialog" {
            $hwnd = $keyboard::FindForegroundOwnedWindow($Handle, $ProcessId)
            if ($hwnd -ne [IntPtr]::Zero) {
                $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
                $Report['LastOwnedDialog'] = "$($dialog.Current.ClassName): $($dialog.Current.Name)"
                if ($dialog.Current.ProcessId -eq $ProcessId -and $dialog.Current.ClassName -ceq '#32770' -and $dialog.Current.Name -ceq $Title) {
                    @{ Element = $dialog; Handle = $hwnd; Title = $Title }
                }
            }
        }
    }

    function Submit-NativeSavePicker($Picker, [string] $Path) {
        if ([IO.Path]::GetDirectoryName($Path) -cne $Scenario.TargetFolder) { throw 'The picker target is outside the test folder.' }
        Navigate-NativePickerFolder $Picker $Scenario.TargetFolder $Scenario.FolderMarker
        $filename = [IO.Path]::GetFileName($Path)
        $field = Wait-ForDesktop "Find the editable File name control in '$($Picker.Title)'" {
            if (!$keyboard::IsForeground($Picker.Handle, $ProcessId)) { return }
            $filenameHost = Find-Element $Picker.Element 'FileNameControlHost'
            if (!$filenameHost -or $filenameHost.Current.ProcessId -ne $ProcessId) { return }
            # Shell may expose its native Edit as an automation Pane, without a ValuePattern.
            $condition = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ClassNameProperty, 'Edit')
            $candidates = @($filenameHost.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition) |
                Where-Object { $_.Current.ProcessId -eq $ProcessId -and $_.Current.IsEnabled -and !$_.Current.IsOffscreen })
            $Report['LastPickerFilenameEditCount'] = $candidates.Count
            if ($candidates.Count -eq 1) {
                $id = [IntPtr] $candidates[0].Current.NativeWindowHandle
                if ($id -ne [IntPtr]::Zero -and $null -ne $keyboard::ReadDialogEditText($Picker.Handle, $ProcessId, $id)) {
                    return $id
                }
            }
        }
        if (!$keyboard::TryClickDialogEdit($Picker.Handle, $ProcessId, $field)) {
            throw 'The owned filename edit was not safe to click.'
        }
        $null = Wait-ForDesktop "Focus the owned File name edit in '$($Picker.Title)'" {
            $keyboard::IsDialogEditFocused($Picker.Handle, $ProcessId, $field)
        }
        $keyboard::Chord($Picker.Handle, $ProcessId, @($control, 0x1e), 1)
        if (!$keyboard::IsDialogEditFocused($Picker.Handle, $ProcessId, $field)) { throw 'The filename edit lost keyboard focus.' }
        $keyboard::TypeText($Picker.Handle, $ProcessId, $filename)
        $null = Wait-ForDesktop "Verify the exact File name in '$($Picker.Title)'" {
            $Report['LastPickerFilenameValue'] = $keyboard::ReadDialogEditText($Picker.Handle, $ProcessId, $field)
            $Report['LastPickerFilenameValue'] -ceq $filename
        }
        if (!$keyboard::IsDialogEditFocused($Picker.Handle, $ProcessId, $field)) { throw 'The filename edit lost focus before leaving it.' }
        $keyboard::Chord($Picker.Handle, $ProcessId, @(0x0f), 1) # Tab: commit the pending field edit.
        Save-NativeKeyboardFrame $Picker.Element $Picker.Handle $ProcessId (Join-Path $ReportDirectory 'native-save-as-picker.png') -PhysicalPixels
        if ($keyboard::ReadDialogEditText($Picker.Handle, $ProcessId, $field) -cne $filename) {
            throw 'The verified filename changed before submission.'
        }
        $Report.FilenameWitnesses.Add([ordered]@{ Dialog = $Picker.Title; FileName = $filename })
        Invoke-NativePickerButton $Picker 1 'Save'
    }

    function Submit-NativeOpenPicker($Picker) {
        Navigate-NativePickerFolder $Picker $Scenario.TargetFolder $Scenario.FolderMarker
        $name = [IO.Path]::GetFileName($Scenario.Incoming)
        $stem = [IO.Path]::GetFileNameWithoutExtension($Scenario.Incoming)
        $item = Wait-ForDesktop 'Find the exact incoming file in the owned Open File list' {
            if (!$keyboard::IsForeground($Picker.Handle, $ProcessId)) { return }
            $condition = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
            $items = @($Picker.Element.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition) |
                Where-Object { $_.Current.ProcessId -eq $ProcessId -and $_.Current.IsEnabled -and !$_.Current.IsOffscreen })
            $Report['LastOpenFileListItems'] = @($items | ForEach-Object { $_.Current.Name })
            $matches = @($items | Where-Object { $_.Current.Name -ceq $name -or $_.Current.Name -ceq $stem })
            if ($matches.Count -eq 1) { return $matches[0] }
        }
        if (!$keyboard::IsForeground($Picker.Handle, $ProcessId)) { throw 'The picker lost the foreground before selecting the incoming file.' }
        $selection = $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        $selection.Select()
        $null = Wait-ForDesktop 'Verify the incoming file is selected in the owned Open File list' {
            $keyboard::IsForeground($Picker.Handle, $ProcessId) -and $selection.Current.IsSelected
        }
        $Report['OpenListSelection'] = $item.Current.Name
        Save-NativeKeyboardFrame $Picker.Element $Picker.Handle $ProcessId (Join-Path $ReportDirectory 'native-open-file-picker.png') -PhysicalPixels
        Invoke-NativePickerButton $Picker 1 'Open'
    }

    function Invoke-NativePickerButton($Picker, [int] $Id, [string] $Label) {
        $Report.Stage = "Click the native '$Label' button in '$($Picker.Title)'"
        if ($keyboard::TryClickDialogButton($Picker.Handle, $ProcessId, $Id)) { return }
        $button = Wait-ForDesktop "Find the native '$Label' button in '$($Picker.Title)'" {
            $condition = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
            $buttons = $Picker.Element.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
            $Report['LastPickerButtons'] = @($buttons | ForEach-Object { "$($_.Current.AutomationId): $($_.Current.Name)" })
            foreach ($candidate in $buttons) {
                if ($candidate.Current.Name -ceq $Label -and $candidate.Current.IsEnabled) { return $candidate }
            }
        }
        if (-not $keyboard::IsForeground($Picker.Handle, $ProcessId)) { throw "The picker lost the foreground before '$Label'." }
        $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    }

    function Navigate-NativePickerFolder($Picker, [string] $Path, [string] $Marker) {
        $Report.Stage = "Navigate the owned '$($Picker.Title)' address bar"
        $keyboard::Chord($Picker.Handle, $ProcessId, @($control, 0x26), 1) # Ctrl+L: address bar.
        Start-Sleep -Milliseconds 150
        $focused = [System.Windows.Automation.AutomationElement]::FocusedElement
        if ($focused) {
            $Report['LastPickerAddressFocus'] = "$($focused.Current.ControlType.ProgrammaticName): $($focused.Current.AutomationId)"
            if ($focused.Current.AutomationId -eq 'SearchEditBox') { throw 'The location shortcut focused Search, not the address bar.' }
        }
        # The shell may not surface the transient address edit through UIA.
        # Both keystrokes and navigation proof remain scoped to the same owned HWND.
        $keyboard::TypeText($Picker.Handle, $ProcessId, $Path)
        Start-Sleep -Milliseconds 100
        $keyboard::Chord($Picker.Handle, $ProcessId, @(0x1c), 1)
        $null = Wait-ForDesktop "Verify '$($Picker.Title)' browsed the fixture folder" {
            $condition = [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::NameProperty, $Marker)
            $keyboard::IsForeground($Picker.Handle, $ProcessId) -and
                $null -ne $Picker.Element.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        }
    }

    $null = Wait-ForDesktop 'Restore the seeded document and Explorer root' {
        (Test-PickerTab $Scenario.Source) -and (Test-ExplorerFolder $Scenario.OriginalFolder)
    }
    $null = Wait-ForDesktop 'Activate the test-owned workbench' { $keyboard::TryActivate($Handle, $ProcessId) }
    $keyboard::Chord($Handle, $ProcessId, @($control, 0x12), 1) # Ctrl+E: focus editor.
    Start-Sleep -Milliseconds 100
    $keyboard::Chord($Handle, $ProcessId, @($control, 0x1e), 1) # Ctrl+A
    Start-Sleep -Milliseconds 65
    $keyboard::TypeText($Handle, $ProcessId, $Scenario.Draft)
    Start-Sleep -Milliseconds 150
    Save-NativeKeyboardFrame $Window $Handle $ProcessId (Join-Path $ReportDirectory 'native-picker-draft.png') -PhysicalPixels

    $folder = Open-NativePicker 'Open Folder' @($control, $shift, 0x18)
    Navigate-NativePickerFolder $folder $Scenario.TargetFolder $Scenario.FolderMarker
    Save-NativeKeyboardFrame $folder.Element $folder.Handle $ProcessId (Join-Path $ReportDirectory 'native-open-folder-picker.png') -PhysicalPixels
    Invoke-NativePickerButton $folder 2 'Cancel'
    Wait-ForPickerOwner
    if (!(Test-ExplorerFolder $Scenario.OriginalFolder)) { throw 'Canceling Open Folder switched the workspace.' }
    $folder = Open-NativePicker 'Open Folder' @($control, $shift, 0x18)
    Navigate-NativePickerFolder $folder $Scenario.TargetFolder $Scenario.FolderMarker
    Invoke-NativePickerButton $folder 1 'Select Folder'
    $null = Wait-ForDesktop 'Verify the workbench switched to the exact folder selected in Windows' {
        Test-ExplorerFolder $Scenario.TargetFolder
    }
    if (!(Test-PickerTab $Scenario.Source) -or !(Test-NativePickerBytes $Scenario.Source $Scenario.OriginalBytes)) {
        throw 'Switching folders replaced the original tab or touched its saved bytes.'
    }
    $Report.Checks.Add('Open Folder opened the selected bracketed path and kept the original file and tab.')

    $save = Open-NativePicker 'Save Script As' @($control, $shift, 0x1f)
    Navigate-NativePickerFolder $save $Scenario.TargetFolder $Scenario.FolderMarker
    Invoke-NativePickerButton $save 2 'Cancel'
    Wait-ForPickerOwner
    if ([IO.File]::Exists($Scenario.Copy) -or !(Test-NativePickerBytes $Scenario.Source $Scenario.OriginalBytes)) {
        throw 'Canceling Save As wrote a file.'
    }
    $save = Open-NativePicker 'Save Script As' @($control, $shift, 0x1f)
    Submit-NativeSavePicker $save $Scenario.Copy
    try {
        $null = Wait-ForDesktop 'Verify the copy contains the retained UTF-16 draft and owns the tab' {
            $Report['SaveStatus'] = Get-PickerStatus
            $Report['SavedTabObserved'] = Test-PickerTab $Scenario.Copy
            $Report['SavedCopyExists'] = [IO.File]::Exists($Scenario.Copy)
            $Report['SavedBytesMatch'] = Test-NativePickerBytes $Scenario.Copy $Scenario.SavedBytes
            $Report.SavedTabObserved -and $Report.SavedBytesMatch
        }
    }
    catch {
        if ($Report['SavedCopyExists']) {
            $actual = [IO.File]::ReadAllBytes($Scenario.Copy)
            $Report['SavedCopyLength'] = $actual.Length
            if ($actual.Length -le 256) { $Report['SavedCopyBytes'] = [Convert]::ToBase64String($actual) }
        }
        $Report['FixtureFilesAfterSave'] = @(Get-ChildItem -LiteralPath $Scenario.TargetFolder,$Scenario.OriginalFolder -File |
            ForEach-Object { $_.Name })
        $activeDialog = $keyboard::FindForegroundOwnedWindow($Handle, $ProcessId)
        if ($activeDialog -ne [IntPtr]::Zero) {
            $element = [System.Windows.Automation.AutomationElement]::FromHandle($activeDialog)
            $Report['DialogAfterSave'] = $element.Current.Name
            Save-NativeKeyboardFrame $element $activeDialog $ProcessId (Join-Path $ReportDirectory 'native-picker-save-failure.png') -PhysicalPixels
        }
        else {
            Save-NativeKeyboardFrame $Window $Handle $ProcessId (Join-Path $ReportDirectory 'native-picker-save-failure.png') -PhysicalPixels
        }
        throw
    }
    if (!(Test-NativePickerBytes $Scenario.Source $Scenario.OriginalBytes)) { throw 'Save As modified the original.' }
    $Report['CopySha256'] = (Get-FileHash -LiteralPath $Scenario.Copy -Algorithm SHA256).Hash
    $Report.Checks.Add('Cancel kept the draft. Save As wrote the exact UTF-16 BOM and Unicode text to the new path only.')

    $open = Open-NativePicker 'Open File' @($control, 0x18)
    Submit-NativeOpenPicker $open
    $null = Wait-ForDesktop 'Verify Open File selected the exact incoming file' {
        (Test-PickerTab $Scenario.Incoming) -and (Get-PickerStatus) -ceq "Opened $([IO.Path]::GetFileName($Scenario.Incoming))"
    }
    Wait-ForPickerOwner
    Save-NativeKeyboardFrame $Window $Handle $ProcessId (Join-Path $ReportDirectory 'native-reopened-editor.png') -PhysicalPixels
    $Report.Checks.Add('Open File added the selected bracketed filename after Save As.')
}
