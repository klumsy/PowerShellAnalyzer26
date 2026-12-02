using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceVariableNavigationUiTests
{
    [AvaloniaFact]
    public async Task PointerReferencesUseTheVariableInTheClickedExpansionEvenWithAnotherVariableUnderTheCaret()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var draft = shell.ViewModel.SelectedDocument!;
        const string source = """
            $unrelated = 7
            function Show-Route {
                $options = @{ InputObject = 'North ridge' }
                "Route: $($options.InputObject)"
                Write-Output @options
            }
            'Literal: ${options}'
            """;
        draft.Text = source;
        var owner = shell.Window;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(owner, "Editor");
        var view = editor.TextArea.TextView;
        await UiTestHost.WaitForAsync(() => editor.Text == source && view.VisualLinesValid);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = 3;
        var read = source.LastIndexOf("$options", StringComparison.Ordinal);
        var action = await OpenActionAsync("Find References");
        Assert.Equal(3, editor.CaretOffset);
        Assert.DoesNotContain(view.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Break on Variable Write"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(TopLevel.GetTopLevel(action)!,
            "editor-interpolated-variable-menu.png", shell.ContentRoot)));
        ClickAction(action);

        await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<WorkspaceReferencesWindow>().Any());
        var dialog = Assert.Single(owner.OwnedWindows.OfType<WorkspaceReferencesWindow>());
        var list = dialog.FindControl<ListBox>("ReferenceList")!;
        await UiTestHost.WaitForAsync(() => list.Items.Count == 3 && list.IsKeyboardFocusWithin);
        var uses = list.Items.Cast<WorkspaceReference>().ToArray();
        Assert.Equal(["Assignment", "Read", "Splat"], uses.Select(row => row.Kind));
        Assert.Equal(read, uses[1].Offset);
        Assert.Equal(source, draft.Text);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        dialog.Close();
        await UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused && view.ContextMenu is null);

        ClickAction(await OpenActionAsync("Go to Definition"));
        var definition = source.IndexOf("$options", StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused && editor.CaretOffset == definition);
        Assert.True(shell.ViewModel.NavigateSourceBackCommand.CanExecute(null));
        shell.ViewModel.NavigateSourceBackCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => editor.CaretOffset == read + 3);

        ClickSource(source.IndexOf("${options}", StringComparison.Ordinal) + 3);
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Null(view.ContextMenu);

        async Task<MenuItem> OpenActionAsync(string header)
        {
            ClickSource(read + 3);
            await UiTestHost.WaitForAsync(() => view.ContextMenu is { IsOpen: true } menu &&
                menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, header) && item.Bounds.Width > 0));
            return Assert.Single(view.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, header));
        }

        static void ClickAction(MenuItem item)
        {
            var popup = TopLevel.GetTopLevel(item)!;
            var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
            popup.MouseMove(point);
            popup.MouseDown(point, MouseButton.Left);
            popup.MouseUp(point, MouseButton.Left);
        }

        void ClickSource(int offset)
        {
            view.EnsureVisualLines();
            var location = new TextViewPosition(editor.Document.GetLocation(offset));
            var point = view.GetVisualPosition(location, VisualYPosition.TextMiddle) - view.ScrollOffset + new Vector(1, 0);
            var client = view.TranslatePoint(point, owner)!.Value;
            owner.MouseMove(client);
            owner.MouseDown(client, MouseButton.Right);
            owner.MouseUp(client, MouseButton.Right);
        }
    }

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
