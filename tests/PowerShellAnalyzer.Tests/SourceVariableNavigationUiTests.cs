using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceVariableNavigationUiTests
{
    [AvaloniaFact]
    public async Task KeyboardNavigatesAnUnsavedLocalAndSelectsItsExactSplatFromReferences()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var draft = shell.ViewModel.SelectedDocument!;
        var runspace = shell.ViewModel.SelectedRunspace!;
        const string source = """
            #region @1 Prepare route report
            function Show-Route {
                param([string] $Zone = 'North')
                $options = @{ InputObject = "Route: $Zone" }
                $options.InputObject
                Write-Output @options
                $options = @{ InputObject = 'archive' }
            }
            #endregion
            """;
        draft.Text = source;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        Assert.True(editor.TextArea.Focus());
        var definition = source.IndexOf("$options", StringComparison.Ordinal);
        var splat = source.IndexOf("@options", StringComparison.Ordinal);
        editor.CaretOffset = splat + "@options".Length;
        Press(shell.Window, Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => editor.CaretOffset == definition);
        Assert.True(editor.TextArea.IsFocused);

        Press(shell.Window, Key.F12, PhysicalKey.F12, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<WorkspaceReferencesWindow>().Any());
        var dialog = Assert.Single(shell.Window.OwnedWindows.OfType<WorkspaceReferencesWindow>());
        var list = dialog.FindControl<ListBox>("ReferenceList")!;
        await UiTestHost.WaitForAsync(() => list.Items.Count == 4 && list.IsKeyboardFocusWithin);
        Assert.Equal(["Assignment", "Read", "Splat", "Assignment"], list.Items.Cast<WorkspaceReference>().Select(row => row.Kind));
        Assert.Contains("local sites", dialog.FindControl<TextBlock>("ReferenceHeading")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "editor-variable-references.png", shell.ContentRoot)));
        Press(dialog, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
        Press(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && editor.SelectionStart == splat);
        Assert.Equal("@options", editor.SelectedText);
        Assert.Equal(source, draft.Text);
        Assert.True(draft.IsDirty);
        Assert.Null(draft.SourcePath);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
    }

    [AvaloniaFact]
    public async Task VariableNavigationWorksAtARealBreakWithoutEvaluatingOrAdvancingTheDebugger()
    {
        var token = TestContext.Current.CancellationToken;
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            const string source = "$routeCount = 5\nWrite-Output $routeCount\n";
            var path = Path.Combine(root.FullName, "Route.ps1");
            await File.WriteAllTextAsync(path, source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var runspace = shell.ViewModel.SelectedRunspace!;
            var window = shell.Window;
            await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
            await shell.ViewModel.OpenDocumentFromPathAsync(path, token);
            var draft = shell.ViewModel.SelectedDocument!;
            Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, 2, cancellationToken: token));
            Press(window, Key.F5, PhysicalKey.F5, RawInputModifiers.None);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && draft.CurrentExecutionLine == 2);
            var stop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
            var transcriptCount = runspace.TranscriptBlocks.Count;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            Assert.True(editor.TextArea.Focus());
            var read = source.LastIndexOf("$routeCount", StringComparison.Ordinal);
            editor.CaretOffset = read + 2;
            Press(window, Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
            await UiTestHost.WaitForAsync(() => editor.CaretOffset == 0);
            Press(window, Key.F12, PhysicalKey.F12, RawInputModifiers.Shift);
            var dialog = Assert.Single(window.OwnedWindows.OfType<WorkspaceReferencesWindow>());
            await UiTestHost.WaitForAsync(() => dialog.FindControl<ListBox>("ReferenceList")!.ItemCount == 2);
            Press(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.None);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && editor.SelectionStart == read);
            Assert.Equal("$routeCount", editor.SelectedText);
            Assert.Same(stop, runspace.CurrentDebuggerStop);
            Assert.Equal(2, draft.CurrentExecutionLine);
            Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);
            Assert.Equal(source, await File.ReadAllTextAsync(path, token));
            Assert.True(await runspace.Session.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, stop.StopId, token));
            await UiTestHost.WaitForAsync(() => !runspace.IsDebuggerStopped && !runspace.IsBusy);
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Press(TopLevel target, Key key, PhysicalKey physical, RawInputModifiers modifiers)
    {
        target.KeyPress(key, modifiers, physical, null);
        if (target.IsVisible) target.KeyRelease(key, modifiers, physical, null);
    }
}
