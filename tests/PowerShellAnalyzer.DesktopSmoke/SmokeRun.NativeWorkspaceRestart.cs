using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;
using WorkbenchApp = PowerShellAnalyzer.App.App;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyNativeWorkspaceRestartAsync(string backend)
    {
        Stage("Close and reopen a split workspace with exact editor positions");
        var services = WorkbenchApp.Services!;
        var sessions = services.GetRequiredService<IWorkspaceSessionStore>();
        var windowHosts = new Dictionary<MainWindow, IHost>();
        var closeAttempts = new List<object>();
        _report["WorkspaceCloseAttempts"] = closeAttempts;
        var profile = Path.Combine(scratch, "Restart Profile");
        var folder = Directory.CreateDirectory(Path.Combine(scratch, "Field Survey")).FullName;
        var path = Path.Combine(folder, "Relay [survey].ps1");
        var source = string.Join("\r\n", Enumerable.Range(1, 145).Select(index =>
            $"$sample = [pscustomobject]@{{ Station = 'Relay'; Sample = {index}; SignalDb = -43; State = 'Ready' }} # Verify the signal path before sharing the field readings with operations."));
        await File.WriteAllTextAsync(path, source);
        var initial = await OpenAsync();
        WorkspaceEditorPane left;
        WorkspaceEditorPane right;
        try
        {
            var model = Model(initial);
            await model.OpenFolderAsync(folder);
            await model.OpenDocumentFromPathAsync(path);
            model.IsFileExplorerVisible = false;
            var area = initial.FindControl<DocumentAreaView>("DocumentArea")!;
            Require(area.SetEditorSplit(true, focusEditor: true), "Could not enable the split editor in the restart fixture.");
            await WaitUntilAsync(() => Editors(initial) is { Length: 2 } editors && editors.All(editor => editor.Text == source) &&
                editors[1].TextArea.IsFocused && model.OwnsWorkspaceSession);
            var panes = Editors(initial);
            left = await SetViewAsync(panes[0], line: 22, backwards: true, new Vector(20, 280));
            right = await SetViewAsync(panes[1], line: 62, backwards: false, new Vector(34, 960));
            var selected = model.SelectedDocument!;
            Require(!selected.IsDirty && selected.SourcePath == path, "Positioning the editor changed the file or its dirty state.");
            await CloseByKeyAsync(initial, "initial");
        }
        finally { await DisposeAsync(initial); }

        var checkpoint = await sessions.LoadAsync(profile, CancellationToken.None);
        Require(checkpoint is { IsCrashCheckpoint: false, Layout.EditorSplit: true, ActiveTab: >= 0 } &&
            checkpoint.Tabs[checkpoint.ActiveTab] is { Path: var active, EditorView: { } view } &&
            active == path && view.Primary == left && view.Secondary == right,
            "Normal close did not publish the active tab's exact pane positions.");

        var restored = await OpenAsync();
        try
        {
            var model = Model(restored);
            await WaitUntilAsync(() => model.SelectedDocument?.SourcePath == path && model.WorkspaceFolderPath == folder &&
                Editors(restored) is { Length: 2 } panes && ReadView(panes[0]) == left && ReadView(panes[1]) == right,
                () => $"The exact split positions did not return after reopening: {model.StatusText}; " +
                    $"panes: {string.Join(", ", Editors(restored).Select(ReadView))}.");
            Require(await File.ReadAllTextAsync(path) == source && !model.SelectedDocument!.IsDirty,
                "Restoring the workspace changed the saved source.");
            await CaptureAsync(restored, $"{backend}-restart-editor-views.png");
            await CloseByKeyAsync(restored, "restored");
        }
        finally { await DisposeAsync(restored); }

        Stage("Discard historical pane positions for changed disk content");
        await File.WriteAllTextAsync(path, source.Replace("Relay", "Depot", StringComparison.Ordinal));
        var changed = await OpenAsync();
        try
        {
            var model = Model(changed);
            await WaitUntilAsync(() => model.SelectedDocument?.SourcePath == path && Editors(changed) is { Length: 2 } panes &&
                panes.All(editor => editor.Text.Contains("Depot", StringComparison.Ordinal)));
            Require(Editors(changed).All(editor => editor.SelectionLength == 0) &&
                model.SelectedDocument?.SecondaryEditorViewState is null,
                "The replacement source inherited stale pane positions.");
            await CloseByKeyAsync(changed, "changed-source");
        }
        finally { await DisposeAsync(changed); }

        _report["WorkspaceEditorRestart"] = new { Input = "OS Alt+F4; editor state seeded directly", LeftLine = 22, RightLine = 62,
            ExactSelectionsAndOffsets = true, NormalCheckpoint = true, ChangedSourceRejectsView = true, DiskUnchangedByRestore = true };

        async Task<MainWindow> OpenAsync()
        {
            // Each reopen needs the fresh runspace manager that a new app launch would get.
            var host = Host.CreateDefaultBuilder().ConfigureServices(collection => collection.AddPowerShellAnalyzerApplication()
                .AddPowerShellAnalyzerInfrastructure(Directory.GetCurrentDirectory()).AddPowerShellAnalyzerPowerShell()).Build();
            await host.StartAsync();
            var model = ActivatorUtilities.CreateInstance<MainWindowViewModel>(host.Services, profile, true, WorkspaceSessionPersistence.Enabled);
            var window = new MainWindow
            {
                DataContext = model, Width = 1060, Height = 740,
                DesktopLifetime = (IClassicDesktopStyleApplicationLifetime)Avalonia.Application.Current!.ApplicationLifetime!,
            };
            windowHosts.Add(window, host);
            window.Show();
            window.Activate();
            try
            {
                await WaitUntilAsync(() => window.IsActive && model.SelectedRunspace is { IsStartingProfile: false, IsBusy: false } &&
                    model.SelectedDocument is not null && !model.IsRestoringWorkspaceSession);
                return window;
            }
            catch
            {
                await DisposeAsync(window);
                throw;
            }
        }

        async Task CloseByKeyAsync(MainWindow window, string phase)
        {
            var deliveredCloses = new List<(WindowClosingEventArgs Args, long ElapsedMs)>(2);
            var elapsed = Stopwatch.StartNew();
            var keySent = false;
            window.Closing += RecordClose;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    await ActivateWindowsTargetAsync(window);
                    SendWindowsKey(window, Key.F4, KeyModifiers.Alt);
                }
                else
                {
                    window.Activate();
                    await WaitUntilAsync(() => window.IsActive);
                    await new X11WorkbenchInput(window).SendAsync(Key.F4, KeyModifiers.Alt);
                }
                keySent = true;
                await WaitUntilAsync(() => !window.IsVisible, () =>
                    $"Normal workspace close did not finish ({phase}). Closing events: " +
                    $"[{string.Join(", ", deliveredCloses.Select(entry => $"{entry.Args.CloseReason} cancel={entry.Args.Cancel}"))}]; " +
                    $"window active: {window.IsActive}; file operation: {Model(window).IsDocumentFileOperationInProgress}; " +
                    $"dirty tabs: {Model(window).Documents.Count(tab => tab.IsDirty)}; status: {Model(window).StatusText}.");
            }
            finally
            {
                window.Closing -= RecordClose;
                var model = Model(window);
                // MainWindow can defer the close after raising Closing. Inspect Cancel after the dispatch completes.
                var closeEvents = deliveredCloses.Select(entry => new
                {
                    Reason = entry.Args.CloseReason.ToString(), CancelAfterClosing = entry.Args.Cancel, entry.ElapsedMs
                }).ToArray();
                closeAttempts.Add(new { Phase = phase, KeySent = keySent, CloseEvents = closeEvents,
                    WindowClosed = !window.IsVisible, WindowActive = window.IsActive, model.IsDocumentFileOperationInProgress,
                    model.IsProfileWritePending, model.OwnsWorkspaceSession, DirtyTabs = model.Documents.Count(tab => tab.IsDirty),
                    model.StatusText, ElapsedMs = elapsed.ElapsedMilliseconds });
                if (window.IsVisible)
                {
                    try { await CaptureAsync(window, $"{backend}-workspace-close-{phase}-failed.png"); }
                    catch (Exception error) { Console.Error.WriteLine($"Could not capture the failed close target: {error.Message}"); }
                }
            }

            void RecordClose(object? sender, WindowClosingEventArgs args) => deliveredCloses.Add((args, elapsed.ElapsedMilliseconds));
        }

        async Task DisposeAsync(MainWindow window)
        {
            using var host = windowHosts[window];
            windowHosts.Remove(window);
            var model = Model(window);
            if (window.IsVisible)
            {
                window.DataContext = null;
                window.Close();
            }
            await model.DisposeAsync();
            await host.StopAsync();
        }

        static MainWindowViewModel Model(MainWindow window) => (MainWindowViewModel)window.DataContext!;
        static TextEditor[] Editors(MainWindow window) => window.GetVisualDescendants().OfType<DocumentEditorView>()
            .Where(view => view.IsEffectivelyVisible).OrderBy(view => view.IsSecondaryPane)
            .Select(view => view.FindControl<TextEditor>("Editor")).OfType<TextEditor>()
            .Where(editor => editor.IsEffectivelyVisible && editor.Bounds is { Width: > 0, Height: > 0 }).ToArray();

        static async Task<WorkspaceEditorPane> SetViewAsync(TextEditor editor, int line, bool backwards, Vector offset)
        {
            var start = editor.Document.GetLineByNumber(line).Offset;
            var (anchor, active) = backwards ? (start + 11, start + 2) : (start + 2, start + 11);
            editor.CaretOffset = active;
            editor.TextArea.Selection = Selection.Create(editor.TextArea, anchor, active);
            var view = editor.TextArea.TextView;
            var scroll = (IScrollable)view;
            await WaitUntilAsync(() => view.VisualLinesValid && scroll.Extent.Width - scroll.Viewport.Width >= offset.X &&
                scroll.Extent.Height - scroll.Viewport.Height >= offset.Y);
            scroll.Offset = offset;
            await WaitUntilAsync(() => view.VisualLinesValid && view.ScrollOffset == offset);
            return ReadView(editor);
        }

        static WorkspaceEditorPane ReadView(TextEditor editor)
        {
            var selection = editor.TextArea.Selection;
            var caret = editor.CaretOffset;
            var view = editor.TextArea.TextView;
            return new(caret, selection.IsEmpty ? caret : editor.Document.GetOffset(selection.StartPosition.Location),
                selection.IsEmpty ? caret : editor.Document.GetOffset(selection.EndPosition.Location), view.HorizontalOffset, view.VerticalOffset);
        }
    }
}
