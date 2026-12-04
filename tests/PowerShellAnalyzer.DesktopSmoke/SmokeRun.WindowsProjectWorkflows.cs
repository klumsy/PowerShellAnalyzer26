using Avalonia;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.ReleaseVerification;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyWindowsProjectWorkflowsAsync(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace)
    {
        window.Width = 980;
        window.Height = 670;
        await ActivateWindowsTargetAsync(window);
        await WaitUntilAsync(() => !runspace.IsBusy && !runspace.IsStartingProfile && runspace.ProviderItems.Count > 0);
        _report["Input"] = "Win32 SendInput scan codes and Unicode text; automation peers for fixture setup";
        _report["RenderScaling"] = window.RenderScaling;
        await VerifyNativeSourceToolsAsync(window, owner, runspace, "win32", WaitForWindowsInputAsync, SendToAsync, TypeAsync);
        await VerifyNativeRecentAuthoringAsync(window, owner, runspace, "win32", WaitForWindowsInputAsync, SendToAsync);
        await VerifyNativeKeptResultsFilterAsync(window, runspace, SubmitAsync, "win32", WaitForWindowsInputAsync, SendToAsync, TypeAsync);
        await VerifyNativeCapturedResultsAsync(window, owner, runspace, SubmitAsync, "win32", WaitForWindowsInputAsync, SendToAsync);
        await VerifyNativeQuickHistoryAsync(window, runspace, SubmitAsync, "win32", WaitForWindowsInputAsync, SendToAsync, TypeAsync, RepeatEnterAsync);
        await VerifyNativeWorkbenchMenusAsync(window, owner, runspace, SubmitAsync, SendAsync, "win32");
        await VerifyNativeAssignedSurveyAndInspectorAsync(window, owner, runspace, SubmitAsync, SendAsync, "win32");
        await VerifyWindowsSignalSurveyAsync(window, owner, runspace);
        await VerifyWindowsComparisonFindAsync(window, runspace);
        await ActivateWindowsTargetAsync(window);
        await VerifyNativeAuthoringAndHierarchyAsync(window, owner, runspace, SubmitAsync, SendAsync, "win32");
        await VerifyNativeWorkspaceRestartAsync("win32");

        Task SubmitAsync(string script, int count) => SubmitWindowsFixtureAsync(window, runspace, script, count);
        static Task WaitForWindowsInputAsync(Window target) => WaitUntilAsync(() => target.IsActive &&
            target.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var handle } &&
            NativeWindowsKeyboard.IsForeground(handle, Environment.ProcessId),
            () => $"The OS did not give keyboard focus to '{target.Title}'.");
        Task SendAsync(Key key, KeyModifiers modifiers) => SendToAsync(window, key, modifiers);
        static Task SendToAsync(Window target, Key key, KeyModifiers modifiers)
        {
            SendWindowsKey(target, key, modifiers);
            return Task.CompletedTask;
        }

        static Task TypeAsync(Window target, string text)
        {
            NativeWindowsKeyboard.TypeText(ForegroundWindowsHandle(target), Environment.ProcessId, text);
            return Task.CompletedTask;
        }

        static Task RepeatEnterAsync(Window target)
        {
            var handle = ForegroundWindowsHandle(target);
            return Task.Run(() => NativeWindowsKeyboard.RepeatKeyDown(handle, Environment.ProcessId, 0x1c, 4));
        }
    }

    private async Task VerifyWindowsSignalSurveyAsync(MainWindow window, MainWindowViewModel owner, RunspaceTabViewModel runspace)
    {
        Stage("Author a split-module project with Win32 editor and REPL input");
        const string helper = "SignalSurvey/Modules/Public/Readings/Get-PSASignalReading.ps1";
        const string call = "Get-PSASignalReading";
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SignalSurvey");
        var workspace = Directory.CreateDirectory(Path.Combine(scratch, "Survey's project")).FullName;
        foreach (var source in Directory.EnumerateFiles(fixture, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(workspace, Path.GetRelativePath(fixture, source));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(source, copy);
        }

        var location = Directory.CreateDirectory(Path.Combine(scratch, "Other working folder")).FullName;
        var context = runspace.Session.CaptureProviderLocationContext()!;
        var moved = await runspace.Session.TrySetProviderLocationAsync(context, "FileSystem::" + location);
        Require(moved.Error is null, $"Could not set the runspace location: {moved.Error}");
        var path = Path.Combine(workspace, "Survey.ps1");
        var saved = await File.ReadAllTextAsync(path);
        var revision = runspace.LatestExecutionRequestId;
        owner.AutoParse = false;
        await owner.OpenFolderAsync(workspace);
        await owner.OpenDocumentFromPathAsync(path);
        var caller = owner.SelectedDocument!;
        var view = await ActiveEditorAsync();
        var editor = FindByName<TextEditor>(view, "Editor");
        Require(caller.SourcePath == path && editor.Text == saved && view.FocusEditor(), "The survey draft was not loaded or focused.");
        editor.CaretOffset = saved.IndexOf("'North Lab'", StringComparison.Ordinal) + "'North".Length;
        SendWindowsKey(window, Key.Space, KeyModifiers.Control);
        await WaitUntilAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("'North Ridge'"),
            () => $"The survey completion is missing: {string.Join(", ", view.VisibleCompletionItems)}.");
        SendWindowsKey(window, Key.Down);
        SendWindowsKey(window, Key.Tab);
        var draft = saved.Replace("'North Lab'", "'North Ridge'", StringComparison.Ordinal);
        await WaitUntilAsync(() => caller.Text == draft && !view.IsCompletionWindowOpen,
            () => $"The named station was not replaced exactly. Draft: {caller.Text}");
        editor.CaretOffset = draft.IndexOf("'North Ridge'", StringComparison.Ordinal) + 4;
        SendWindowsKey(window, Key.Space, KeyModifiers.Control | KeyModifiers.Shift);
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text?.Replace('\\', '/') == "Module file | SignalSurvey | " + helper &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        await CaptureAsync(window, "win32-survey-signature.png");

        Stage("Navigate to the exact helper and run the unsaved survey from another directory");
        var callOffset = draft.IndexOf(call, StringComparison.Ordinal) + 4;
        editor.CaretOffset = callOffset;
        SendWindowsKey(window, Key.F12, KeyModifiers.Alt);
        var destination = Path.Combine(workspace, helper.Replace('/', Path.DirectorySeparatorChar));
        await WaitUntilAsync(() => owner.SelectedDocument?.SourcePath == destination);
        view = await ActiveEditorAsync();
        editor = FindByName<TextEditor>(view, "Editor");
        Require(editor.CaretOffset == editor.Text.IndexOf(call, StringComparison.Ordinal), "Source jump missed the actual declaration.");
        SendWindowsKey(window, Key.OemMinus, KeyModifiers.Control);
        await WaitUntilAsync(() => ReferenceEquals(owner.SelectedDocument, caller));
        view = await ActiveEditorAsync();
        editor = FindByName<TextEditor>(view, "Editor");
        Require(editor.CaretOffset == callOffset && caller.IsDirty && await File.ReadAllTextAsync(path) == saved &&
            runspace.LatestExecutionRequestId == revision, "Source authoring unexpectedly ran, saved, or lost the original caret.");

        var execution = runspace.ExecutionRevision;
        SendWindowsKey(window, Key.F5, KeyModifiers.Control);
        await WaitUntilAsync(() => !runspace.IsBusy && runspace.ExecutionRevision > execution &&
            runspace.VisibleResultRows.Any(row => row["Station"] == "North Ridge" && row.GetCapturedChartNumber("SignalDb") == -43),
            () => $"The completed project did not return the expected signal: {runspace.StatusText}");
        Require(runspace.StatusText == "Completed with 2 outputs and 0 errors." && caller.IsDirty &&
            await File.ReadAllTextAsync(path) == saved && string.Equals(
                await runspace.Session.TryGetFileSystemLocationAsync(runspace.Session.CaptureProviderLocationContext()!),
                location, StringComparison.OrdinalIgnoreCase), "The named draft run did not preserve location or save state.");
        Require(view.FocusEditor(), "Could not refocus the survey draft.");
        SendWindowsKey(window, Key.S, KeyModifiers.Control);
        await WaitUntilAsync(() => !caller.IsDirty && File.ReadAllText(path) == draft);

        Stage("Accept a live module parameter completion in the Windows command input");
        var input = FindById<TextBox>(window, "PsaConsoleInput");
        const string prefix = "SignalSurvey\\Get-PSASignalReading -Station ";
        Peer<IValueProvider>(input).SetValue(prefix + "'South'");
        input.CaretIndex = input.Text!.Length - 1;
        Require(input.Focus(), "Could not focus the survey command input.");
        var liveRevision = runspace.LatestExecutionRequestId;
        SendWindowsKey(window, Key.Space, KeyModifiers.Control);
        await WaitUntilAsync(() => runspace.CommandSuggestions.Any(row => row.Item.CompletionText.Trim('\'') == "South Landing"));
        SendWindowsKey(window, Key.Tab);
        await WaitUntilAsync(() => input.Text == prefix + "'South Landing'" && runspace.CommandSuggestions.Count == 0);
        Require(runspace.LatestExecutionRequestId == liveRevision, "Accepting a live completion submitted the command.");
        _report["SignalSurvey"] = new { Definition = helper, Completion = "North Ridge", SignatureParameter = "-Station",
            SignalDb = -43, OutputCount = 2, LocationUnchanged = true, SavedByShortcut = true, LiveCompletion = "South Landing" };

        async Task<DocumentEditorView> ActiveEditorAsync()
        {
            await WaitUntilAsync(() => window.GetVisualDescendants().OfType<DocumentEditorView>()
                .Any(control => control.IsEffectivelyVisible && ReferenceEquals(control.DataContext, owner.SelectedDocument)));
            return window.GetVisualDescendants().OfType<DocumentEditorView>()
                .Single(control => control.IsEffectivelyVisible && ReferenceEquals(control.DataContext, owner.SelectedDocument));
        }
    }

    private async Task VerifyWindowsComparisonFindAsync(MainWindow window, RunspaceTabViewModel runspace)
    {
        Stage("Find and review a captured field from a large comparison using Win32 keys");
        const string query = "Validate antenna";
        const string beforeValue = "Field crew\r\nScheduled\r\n";
        const string afterValue = "Field crew\r\nValidate antenna  \r\n";
        await SubmitWindowsFixtureAsync(window, runspace, """
            1..80 | ForEach-Object { [pscustomobject]@{ StationId=('Relay {0:000}' -f $_); Reading=$_; Outcome="Field crew`r`nScheduled`r`n" } }
            """, 80);
        var baseline = runspace.CaptureOutputHistory()[0].Number;
        await SubmitWindowsFixtureAsync(window, runspace, """
            1..80 | ForEach-Object { [pscustomobject]@{ StationId=('Relay {0:000}' -f $_); Reading=$_+1
                Outcome=if ($_ -in 72,76) { "Field crew`r`nValidate antenna  `r`n" } else { 'Verified' } } }
            """, 80);
        var current = runspace.CaptureOutputHistory()[0].Number;
        var revision = runspace.LatestExecutionRequestId;
        var capture = runspace.ResultHistory;
        var lastOutput = runspace.ResultRows.Last();
        runspace.CommandText = "# Unsubmitted comparison draft";

        var historyTask = window.ShowOutputHistoryAsync();
        var history = await GetDialogAsync<OutputHistoryWindow>(window);
        Invoke(FindByName<Button>(history, "OutputHistoryCompare"));
        var dialog = await GetDialogAsync<OutputHistoryComparisonWindow>(history);
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        var vm = (OutputHistoryComparisonViewModel)dialog.DataContext!;
        vm.Baseline = vm.Runs.Single(run => run.Run?.Number == baseline);
        vm.Current = vm.Runs.Single(run => run.Run?.Number == current);
        await WaitUntilAsync(() => vm.CanChooseMatch);
        vm.Match = vm.MatchChoices.Single(choice => choice.PropertyName == "StationId");
        await WaitUntilAsync(() => vm.CanSearch && vm.Rows.Count == 80 && Math.Abs(dialog.ClientSize.Width - dialog.MinWidth) < 1);
        var rows = FindByName<DataGrid>(dialog, "CompareRows");
        var fields = FindByName<DataGrid>(dialog, "CompareFields");
        await ActivateWindowsTargetAsync(dialog);
        Require(rows.Focus(), "The compared result grid did not accept keyboard focus.");
        SendWindowsKey(dialog, Key.F, KeyModifiers.Control);
        await WaitUntilAsync(() => dialog.FocusManager?.GetFocusedElement() is TextBox { Name: "CompareFindInput" });
        NativeWindowsKeyboard.TypeText(ForegroundWindowsHandle(dialog), Environment.ProcessId, query);
        var status = FindByName<TextBlock>(dialog, "CompareFindStatus");
        await WaitUntilAsync(() => status.Text == "2 matches");
        SendWindowsKey(dialog, Key.Enter);
        await WaitUntilAsync(() => IsSelected("Relay 072") && IsVisibleSelectedRow());
        SendWindowsKey(dialog, Key.F3);
        await WaitUntilAsync(() => IsSelected("Relay 076"));
        SendWindowsKey(dialog, Key.F3, KeyModifiers.Shift);
        await WaitUntilAsync(() => IsSelected("Relay 072") && status.Text == "1 / 2");
        await CaptureAsync(dialog, "win32-comparison-find.png");

        SendWindowsKey(dialog, Key.Down);
        await WaitUntilAsync(() => fields.IsKeyboardFocusWithin);
        SendWindowsKey(dialog, Key.Enter);
        var values = await GetDialogAsync<ComparedFieldValuesWindow>(dialog);
        await ActivateWindowsTargetAsync(values);
        Require(FindByName<TextBox>(values, "ComparedFieldPath").Text == "Outcome" &&
            FindByName<TextBox>(values, "ComparedFieldBaselineValue").Text == beforeValue &&
            FindByName<TextBox>(values, "ComparedFieldCurrentValue").Text == afterValue,
            "Find opened the wrong captured values or did not preserve whitespace.");
        var clipboard = values.Clipboard!;
        await clipboard.SetTextAsync("No compared capture copied yet");
        Require(FindByName<Button>(values, "ComparedFieldCopyCurrent").Focus(), "Could not focus Copy Current.");
        SendWindowsKey(values, Key.Enter);
        await WaitUntilAsync(() => FindByName<TextBlock>(values, "ComparedFieldNotice").Text == "Copied current value.");
        Require(await clipboard.TryGetTextAsync() == afterValue, "The Windows clipboard did not preserve the exact captured text.");
        SendWindowsKey(values, Key.Escape);
        await WaitUntilAsync(() => !values.IsVisible && fields.IsKeyboardFocusWithin);
        await ActivateWindowsTargetAsync(dialog);
        SendWindowsKey(dialog, Key.Escape);
        await WaitUntilAsync(() => dialog.IsVisible && rows.IsKeyboardFocusWithin && dialog.FindControl<Border>("CompareFindBar")?.IsVisible == false);
        Require(IsSelected("Relay 072") && ReferenceEquals(capture, runspace.ResultHistory) &&
            ReferenceEquals(lastOutput, runspace.ResultRows.Last()) && revision == runspace.LatestExecutionRequestId &&
            runspace.CommandText == "# Unsubmitted comparison draft", "Navigating compared output changed the active capture or draft.");
        SendWindowsKey(dialog, Key.Escape);
        await WaitUntilAsync(() => !dialog.IsVisible && history.IsVisible);
        history.Close();
        await historyTask;
        _report["ComparedOutputFind"] = new { Baseline = baseline, Current = current, Rows = 80, Match = "Relay 072",
            Field = "Outcome", ClientWidth = dialog.MinWidth, CopyPreservedCrLfAndSpaces = true, LiveOutputUnchanged = true };

        bool IsSelected(string station) => vm.SelectedRow?.Identity == station + "  [String]" &&
            fields.SelectedItem is CapturedOutputComparison.ComparedOutputField { Name: "Outcome" };
        bool IsVisibleSelectedRow() => rows.GetVisualDescendants().OfType<DataGridRow>().Any(row =>
            ReferenceEquals(row.DataContext, vm.SelectedRow) && row.TranslatePoint(new Point(0, row.Bounds.Height / 2), rows)
                is { Y: > 0 } center && center.Y < rows.Bounds.Height);
    }

    private static async Task ActivateWindowsTargetAsync(Window target)
    {
        Require(target.TryGetPlatformHandle() is { HandleDescriptor: "HWND" }, "Native Windows verification requires a Win32 window.");
        var handle = target.TryGetPlatformHandle()!.Handle;
        target.Activate();
        await WaitUntilAsync(() => NativeWindowsKeyboard.TryActivate(handle, Environment.ProcessId) && target.IsActive,
            () => $"Could not obtain foreground keyboard ownership for '{target.Title}'.");
    }
}
