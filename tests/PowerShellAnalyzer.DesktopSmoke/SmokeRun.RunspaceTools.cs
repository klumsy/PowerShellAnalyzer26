using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyRunspaceToolsAsync(MainWindow window, MainWindowViewModel vm, RunspaceTabViewModel runspace)
    {
        var revision = await VerifyPipelineModuleAsync(window, vm, runspace);

        Stage("Open the native Command Palette and edit the editor appearance");
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<DocumentEditorView>().Any(view => view.IsEffectivelyVisible &&
            ReferenceEquals(view.DataContext, vm.SelectedDocument)));
        var documentView = window.GetVisualDescendants().OfType<DocumentEditorView>().Single(view => view.IsEffectivelyVisible);
        var editor = FindByName<TextEditor>(documentView, "Editor");
        await VerifyRemainingRunspaceToolsAsync(window, vm, runspace, documentView, editor, revision);
    }

    private async Task<long> VerifyPipelineModuleAsync(MainWindow window, MainWindowViewModel vm, RunspaceTabViewModel runspace,
        Func<Key, KeyModifiers, Task>? send = null)
    {
        Stage("Native editor completion through the shipped pipeline-loaded module");
        const string callerName = "66zf-Pipeline-Module-IntelliSense-Demo.ps1";
        const string value = "'North Ridge'";
        const string typo = "'NoTypo'";
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "PipelineModule");
        var workspace = Directory.CreateDirectory(Path.Combine(scratch, send is null ? "Work area [native]" : "Survey's workspace")).FullName;
        foreach (var source in Directory.EnumerateFiles(fixture, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(workspace, Path.GetRelativePath(fixture, source));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination);
        }
        var callerPath = Path.Combine(workspace, callerName);
        var correct = await File.ReadAllTextAsync(callerPath);
        Require(correct.Contains(value, StringComparison.Ordinal), "The published fixture did not contain the expected station argument.");
        var draft = correct.Replace(value, typo, StringComparison.Ordinal);
        await File.WriteAllTextAsync(callerPath, draft);
        vm.AutoParse = false;
        await vm.OpenFolderAsync(workspace);
        await vm.OpenDocumentFromPathAsync(callerPath);
        var caller = vm.SelectedDocument!;
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<DocumentEditorView>().Any(view => view.IsEffectivelyVisible &&
            ReferenceEquals(view.DataContext, caller)));
        var documentView = window.GetVisualDescendants().OfType<DocumentEditorView>().Single(view => view.IsEffectivelyVisible);
        var editor = FindByName<TextEditor>(documentView, "Editor");
        var revision = runspace.LatestExecutionRequestId;
        Require(documentView.FocusEditor(), "The native editor could not receive focus.");
        var caret = editor.Text.IndexOf(typo, StringComparison.Ordinal) + 3;
        Require(caret >= 3 && editor.Text == draft, "The expected demo draft is not in the native editor.");
        editor.CaretOffset = caret;
        await SendAsync(Key.Space, PhysicalKey.Space, KeyModifiers.Control);
        try
        {
            await WaitUntilAsync(() => documentView.IsCompletionWindowOpen && documentView.VisibleCompletionItems.Contains(value),
                () => $"Expected station from the public helper; found {string.Join(", ", documentView.VisibleCompletionItems)}.");
        }
        catch (TimeoutException)
        {
            var workspaceRequest = new WorkspaceCompletionRequest(workspace, new(callerPath, editor.Text, caller.TextRevision), caret, []);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var rows = await runspace.Session.CompleteEditorAsync(workspaceRequest, deadline.Token);
            _report["CompletionDiagnostic"] = new { Focused = editor.TextArea.IsFocused, editor.CaretOffset,
                ServiceRows = rows.Select(row => row.CompletionText).ToArray() };
            throw;
        }
        if (send is not null)
            await CaptureAsync(window, "win32-editor-module-completion.png");
        await SendAsync(Key.Tab, PhysicalKey.Tab);
        await WaitUntilAsync(() => caller.Text == correct && !documentView.IsCompletionWindowOpen);
        Require(await File.ReadAllTextAsync(callerPath) == draft && runspace.LatestExecutionRequestId == revision,
            "IntelliSense wrote to disk or ran the draft.");

        if (send is not null)
        {
            Stage("Run and save the completed module draft with Win32 keys");
            var elsewhere = Directory.CreateDirectory(Path.Combine(scratch, "Other location")).FullName;
            var context = runspace.Session.CaptureProviderLocationContext();
            Require(context is not null, "The runspace was not idle before the named draft run.");
            var location = await runspace.Session.TrySetProviderLocationAsync(context!, elsewhere);
            Require(string.Equals(location.Path, elsewhere, StringComparison.OrdinalIgnoreCase),
                $"Could not change the fixture's location: {location.Error ?? location.Path}.");
            var execution = runspace.ExecutionRevision;
            await send(Key.F5, KeyModifiers.Control);
            await WaitUntilAsync(() => !runspace.IsBusy && runspace.ExecutionRevision > execution &&
                runspace.VisibleResultRows.Any(row => row["Station"] == "North Ridge" &&
                    row.GetCapturedChartNumber("Samples") == 12 && row.GetCapturedChartNumber("CorrectedReading") is > 0),
                () => $"Expected the completed draft's reading, got {runspace.StatusText}.");
            var finalContext = runspace.Session.CaptureProviderLocationContext();
            Require(finalContext is not null &&
                string.Equals(await runspace.Session.TryGetFileSystemLocationAsync(finalContext), elsewhere, StringComparison.OrdinalIgnoreCase) &&
                await File.ReadAllTextAsync(callerPath) == draft,
                "Run Script changed the runspace location or saved the draft.");
            revision = runspace.LatestExecutionRequestId;
            Require(documentView.FocusEditor(), "Run Script did not leave an editable draft.");
            await send(Key.S, KeyModifiers.Control);
            await WaitUntilAsync(() => File.ReadAllText(callerPath) == correct);
            _report["NamedDraft"] = new { Output = "North Ridge", Samples = 12, LocationUnchanged = true, SavedByShortcut = true };
        }

        editor.CaretOffset = correct.LastIndexOf("Get-FieldReading", StringComparison.Ordinal) + 6;
        await SendAsync(Key.F12, PhysicalKey.F12, KeyModifiers.Alt);
        var target = Path.Combine(workspace, "FieldReadings", "Public", "Get-PSAFieldReading.ps1");
        await WaitUntilAsync(() => vm.SelectedDocument?.SourcePath == target);
        _report["PipelineModule"] = new { Completion = value, Definition = Path.GetRelativePath(workspace, target), DraftNotRun = true, DiskUnchanged = true };
        return revision;

        Task SendAsync(Key key, PhysicalKey physical, KeyModifiers modifiers = KeyModifiers.None)
        {
            if (send is not null) return send(key, modifiers);
            Press(editor.TextArea, key, physical, modifiers);
            return Task.CompletedTask;
        }
    }

    private async Task VerifyRemainingRunspaceToolsAsync(MainWindow window, MainWindowViewModel vm, RunspaceTabViewModel runspace,
        DocumentEditorView documentView, TextEditor editor, long revision)
    {
        var sourceText = editor.Text;
        editor.Select(0, 8);
        var selection = editor.SelectedText;
        Require(documentView.FocusEditor(), "The module editor could not receive focus.");
        var appearance = await OpenFromPaletteAsync<EditorAppearanceWindow>(window, editor.TextArea, "editor font size", "Editor Appearance...");
        FindByName<NumericUpDown>(appearance, "AppearanceFontSize").Value = 16;
        Peer<IInvokeProvider>(FindByName<Button>(appearance, "ContrastSyntaxColors")).Invoke();
        await WaitUntilAsync(() => FindByName<TextEditor>(appearance, "AppearancePreview").FontSize == 16);
        await CaptureAsync(appearance, "native-editor-appearance.png");
        Peer<IInvokeProvider>(FindByName<Button>(appearance, "ApplyEditorAppearance")).Invoke();
        await WaitUntilAsync(() => !appearance.IsVisible && editor.FontSize == 16 && editor.TextArea.IsFocused);
        Require(editor.Text == sourceText && editor.SelectedText == selection && runspace.LatestExecutionRequestId == revision,
            "Appearance changed the document, selection, or runspace execution.");
        _report["EditorAppearance"] = new { FontSize = editor.FontSize, RetainedSelection = true, NativeDialog = true };

        Stage("Apply the width to the actual PowerShell formatter");
        var input = FindById<TextBox>(window, "PsaConsoleInput");
        Require(input.Focus(), "The native command input could not receive focus.");
        var display = await OpenFromPaletteAsync<ConsoleDisplayWindow>(window, input, "console output width", "Console Display...");
        FindByName<ComboBox>(display, "ConsoleWidthModePicker").SelectedIndex = (int)ConsoleWidthMode.Fixed;
        FindByName<NumericUpDown>(display, "FixedConsoleColumns").Value = 50;
        FindByName<NumericUpDown>(display, "ConsoleDisplayFontSize").Value = 14;
        Peer<IInvokeProvider>(FindByName<Button>(display, "ApplyConsoleDisplay")).Invoke();
        await WaitUntilAsync(() => !display.IsVisible && input.FontSize == 14 && input.IsFocused);
        Submit(window, "[pscustomobject]@{ BufferColumns=$Host.UI.RawUI.BufferSize.Width; WindowColumns=$Host.UI.RawUI.WindowSize.Width }");
        await WaitUntilAsync(() => !runspace.IsBusy && runspace.VisibleResultRows is [var row] &&
            row["BufferColumns"] == "50" && row["WindowColumns"] == "50");
        _report["ConsoleDisplay"] = new { BufferColumns = 50, WindowColumns = 50, FontSize = input.FontSize };

        Stage("Stop two background runs from an idle tab without changing its draft");
        Require(vm.TryRenameRunspace(runspace, "Fleet import"), "Could not name the first runspace.");
        Submit(window, "'import started'; Start-Sleep -Seconds 60; 'import must not finish'");
        await WaitUntilAsync(() => runspace.IsBusy && runspace.ConsoleTranscript.Contains("import started", StringComparison.Ordinal));
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var inventory = vm.SelectedRunspace!;
        Require(vm.TryRenameRunspace(inventory, "Inventory review"), "Could not name the second runspace.");
        Submit(window, "'inventory started'; Read-Host 'Native smoke prompt'");
        await WaitUntilAsync(() => inventory.PendingHostPrompt is not null && inventory.ConsoleTranscript.Contains("inventory started", StringComparison.Ordinal));
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var idle = vm.SelectedRunspace!;
        input = FindById<TextBox>(window, "PsaConsoleInput");
        Peer<IValueProvider>(input).SetValue("# Native draft remains here");
        Require(input.Focus(), "Could not focus the idle runspace.");
        var review = await OpenFromPaletteAsync<StopRunspacesWindow>(window, input, "stop all", "Stop All...");
        var items = (IReadOnlyList<ReviewedRunspace>)FindByName<ItemsControl>(review, "ReviewedRunspaceList").ItemsSource!;
        Require(items.Select(item => item.State).SequenceEqual(["Running", "Waiting for input"]), "The native review lost a pipeline or prompt.");
        await CaptureAsync(review, "native-stop-all.png");
        Peer<IInvokeProvider>(FindByName<Button>(review, "ConfirmRunspaceStops")).Invoke();
        await WaitUntilAsync(() => !review.IsVisible && !runspace.IsBusy && !inventory.IsBusy && inventory.PendingHostPrompt is null);
        Require(runspace.StatusText == "Execution stopped." && inventory.StatusText == "Execution stopped." && vm.Runspaces.Count == 3 &&
            ReferenceEquals(vm.SelectedRunspace, idle) && idle.CommandText == "# Native draft remains here" && idle.ConsoleInputFontSize == 11.5,
            "Stop All changed a tab, the idle draft, or a runspace's display settings.");
        _report["StopAll"] = new { Stopped = items.Select(item => item.Name).ToArray(), CancelledPrompt = true, IdleDraftUnchanged = true };

        Stage("Read Environment provider help with native row focus");
        idle.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        await vm.RefreshProvidersCommand.ExecuteAsync(null);
        var tree = FindByName<TreeDataGrid>(window, "ProviderTreeGrid");
        var env = idle.ProviderItems.Single(item => item.Name == "Env");
        TreeDataGridRow? envRow = null;
        await WaitUntilAsync(() => (envRow = tree.GetVisualDescendants().OfType<TreeDataGridRow>()
            .FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.Model, env)))?.TryGetCell(0) is not null);
        var location = idle.CurrentLocationPath;
        var cell = envRow!.TryGetCell(0)!;
        Require(cell.Focus(NavigationMethod.Tab), "The provider row could not receive focus.");
        Press(cell, Key.F1, PhysicalKey.F1);
        await WaitUntilAsync(() => idle.SelectedWorkspaceTab == RunspaceWorkspaceTab.Help && idle.HelpContent is
            { CommandType: "Provider", CommandName: "Environment", OnlineHelpUri: not null });
        Require(idle.HelpContent!.ConceptSections.SelectMany(section => section.Blocks).Any(block => block.Text.Contains("Env:", StringComparison.Ordinal)) &&
            idle.CurrentLocationPath == location && !env.HasLoadedChildren && idle.CommandText == "# Native draft remains here",
            "Provider Help read the wrong metadata or changed the runspace.");
        await CaptureAsync(window, "native-provider-help.png");
        _report["ProviderHelp"] = new { Provider = idle.HelpContent.CommandName, Drive = "Env:", LocationUnchanged = true, Offline = true };

        static void Submit(Window owner, string script)
        {
            Peer<IValueProvider>(FindById<TextBox>(owner, "PsaConsoleInput")).SetValue(script);
            Peer<IInvokeProvider>(FindById<Button>(owner, "PsaConsoleRun")).Invoke();
        }
    }

    private static async Task<T> OpenFromPaletteAsync<T>(MainWindow owner, InputElement focus, string search, string title) where T : Window
    {
        var gesture = MainWindow.CommandPaletteGesture;
        Press(focus, gesture.Key, PhysicalKey.P, gesture.KeyModifiers);
        await WaitUntilAsync(() => owner.OwnedWindows.OfType<CommandPaletteWindow>().Any(dialog => dialog.IsVisible));
        var palette = owner.OwnedWindows.OfType<CommandPaletteWindow>().Single();
        var query = FindByName<TextBox>(palette, "PaletteQuery");
        Peer<IValueProvider>(query).SetValue(search);
        await WaitUntilAsync(() => palette.DataContext is CommandPaletteViewModel model && model.Selected?.Title == title && model.CanRun,
            () => $"The palette did not offer {title}.");
        Press(query, Key.Enter, PhysicalKey.Enter);
        await WaitUntilAsync(() => owner.OwnedWindows.OfType<T>().Any(dialog => dialog.IsVisible &&
            dialog.TryGetPlatformHandle() is { Handle: var handle } && handle != IntPtr.Zero));
        return owner.OwnedWindows.OfType<T>().Single(dialog => dialog.IsVisible);
    }
}
