using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class InlineSourceRunUiTests
{
    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public async Task SelectionShortcutRunsExactMultilineSliceInOnlyTheActiveRunspace(RawInputModifiers modifiers)
    {
        using var folder = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        const string selected = "$psaReading = $psaSeed + 2\r\n[pscustomobject]@{ Station = 'North relay'; Reading = $psaReading }";
        const string prefix = "'never before'; ";
        const string suffix = "; 'never after'\n'unselected tail'";
        const string original = "# Saved source is not run or changed\n";
        await File.WriteAllTextAsync(folder.CallerPath, original, token);

        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1150;
        window.Height = 760;
        vm.AutoParse = false;
        var first = Assert.Single(vm.Runspaces);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var active = vm.SelectedRunspace!;
        Assert.NotSame(first, active);
        await SubmitAsync(vm, active, "$psaSeed = 40; Set-Location -LiteralPath '" + folder.Root.Replace("'", "''", StringComparison.Ordinal) + "'");

        await vm.OpenDocumentFromPathAsync(folder.CallerPath, token);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        editor.Text = prefix + selected + suffix;
        editor.Select(prefix.Length, selected.Length);
        Assert.True(view.FocusEditor());
        active.CommandText = "never submit this draft";
        active.CommandCaretIndex = 4;
        Press(window, Key.Enter, PhysicalKey.Enter, modifiers);
        await UiTestHost.WaitForAsync(() => !active.IsBusy && active.VisibleResultRows.Any(row => row["Station"] == "North relay"));

        Assert.Equal(42d, Assert.Single(active.VisibleResultRows).GetCapturedChartNumber("Reading"));
        Assert.Equal(selected, active.LastExecutionScriptText);
        Assert.Contains(active.TranscriptBlocks, block => block.CommandText == selected);
        Assert.Equal("never submit this draft", active.CommandText);
        Assert.Equal(4, active.CommandCaretIndex);
        Assert.Empty(first.ResultRows);
        Assert.DoesNotContain(first.TranscriptBlocks, block => block.HasCommandText);
        Assert.Equal(selected, editor.SelectedText);
        Assert.Equal(prefix + selected + suffix, editor.Text);
        Assert.Equal(original, await File.ReadAllTextAsync(folder.CallerPath, token));
        Assert.True(vm.SelectedDocument!.IsDirty);

        await SubmitAsync(vm, active, "(Get-History | Select-Object -Last 1).CommandLine; $psaReading; (Get-Location).ProviderPath");
        Assert.Equal(new[] { selected, "42", folder.Root }, active.ResultRows.Select(row => row?.ToString()));
    }

    [AvaloniaFact]
    public async Task RunMenuUsesTheSelectedExpressionAndDoesNotExecuteAnEmptySelection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        vm.AutoParse = false;
        var runspace = Assert.Single(vm.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string code = "'previous text'; [Math]::Pow(2, 5); 'following text'";
        const string selection = "[Math]::Pow(2, 5)";
        editor.Text = code;
        Assert.True(view.FocusEditor());
        var runMenu = window.FindControl<MenuItem>("RunMenu")!;
        var item = window.FindControl<MenuItem>("RunSelectionMenuItem")!;
        Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.Contains("Select a contiguous", vm.StatusText);
        Assert.Equal(code, editor.Text);
        Click(runMenu);
        await UiTestHost.WaitForAsync(() => item.IsEffectivelyVisible && item.Bounds.Width > 0);
        Assert.False(item.IsEffectivelyEnabled);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.True(view.FocusEditor());
        editor.Select(code.IndexOf(selection, StringComparison.Ordinal), selection.Length);
        Click(runMenu);
        await UiTestHost.WaitForAsync(() => item.IsEffectivelyVisible && item.IsEffectivelyEnabled && item.Bounds.Width > 0);
        Click(item);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1);
        Assert.Equal("32", Assert.Single(runspace.ResultRows)?.ToString());
        Assert.Equal(selection, runspace.LastExecutionScriptText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "run-selection-menu-result.png", shell.ContentRoot)));

        void Click(Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }

    [AvaloniaTheory]
    [InlineData("line")]
    [InlineData("selection")]
    [InlineData("region")]
    [InlineData("console")]
    public async Task InteractiveRoutesPreservePreviousFailureAndShareLiveRunspaceVariables(string route)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        vm.AutoParse = false;
        var runspace = Assert.Single(vm.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string snippet = "$?; $psaReading = $psaReading + 2; $psaReading";
        string expected = snippet;
        switch (route)
        {
            case "line":
                editor.Text = "'never before'\r\n" + snippet + "\r'never after'";
                editor.CaretOffset = editor.Document.GetLineByNumber(2).Offset + 1;
                break;
            case "selection":
                editor.Text = "'never before'; " + snippet + "; 'never after'";
                editor.Select("'never before'; ".Length, snippet.Length);
                break;
            case "region":
                expected = "#region @2 Reading\n" + snippet + "\n#endregion";
                editor.Text = "'never before'\n" + expected + "\n'never after'";
                break;
        }
        Assert.True(view.FocusEditor());
        await SubmitAsync(vm, runspace, "$psaReading = 40; Write-Error 'expected earlier failure'");
        Assert.Contains("expected earlier failure", runspace.ConsoleTranscript);

        switch (route)
        {
            case "line": Press(window, Key.F7, PhysicalKey.F7); break;
            case "selection": Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control); break;
            case "region": Press(window, Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control); break;
            case "console": await SubmitAsync(vm, runspace, snippet); break;
        }
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 2);
        Assert.Equal(expected, runspace.LastExecutionScriptText.Trim());
        Assert.Equal(new[] { "False", "42" }, runspace.ResultRows.Select(row => row?.ToString()));
        await SubmitAsync(vm, runspace, "$psaReading");
        Assert.Equal("42", Assert.Single(runspace.ResultRows)?.ToString());
    }

    [AvaloniaFact]
    public async Task RectangularSelectionAndBusyRunspaceNeverDispatchCode()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        vm.AutoParse = false;
        var runspace = Assert.Single(vm.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        editor.Text = "'North'\n'South'";
        Assert.True(view.FocusEditor());
        editor.TextArea.Selection = new RectangleSelection(editor.TextArea, new TextViewPosition(1, 1), new TextViewPosition(2, 4));
        Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.False(runspace.IsBusy);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        const string command = "$null = Read-Host 'Hold this execution'; 'resident prompt'";
        runspace.CommandText = command;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.PendingHostPrompt is not null && runspace.IsBusy);
        editor.Select(0, "'North'".Length);
        Assert.True(view.FocusEditor());
        Press(window, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
        Press(window, Key.F7, PhysicalKey.F7);
        await vm.StopCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        Assert.Equal(command, runspace.LastExecutionScriptText);
        Assert.Single(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static async Task SubmitAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace, string text)
    {
        runspace.CommandText = text;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.LastExecutionScriptText == text);
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
