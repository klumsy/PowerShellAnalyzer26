using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptFormattingUiTests
{
    [AvaloniaFact]
    public async Task DocumentShortcutKeepsCaretAndBreakpointsAndUndoesInOneStep()
    {
        using var directory = new TestDirectory();
        await File.WriteAllTextAsync(directory.Script, ScriptWhitespaceFormatterTests.Unformatted, TestContext.Current.CancellationToken);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        vm.AutoParse = false;
        await UiTestHost.WaitForAsync(() => vm.SelectedRunspace?.ProviderItems.Count > 0);
        window.Width = 1120;
        window.Height = 820;
        await vm.OpenFolderAsync(directory.Root, TestContext.Current.CancellationToken);
        await vm.OpenDocumentFromPathAsync(directory.Script, TestContext.Current.CancellationToken);
        var doc = vm.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        Assert.True(view.FocusEditor());
        editor.CaretOffset = editor.Text.IndexOf("+3", StringComparison.Ordinal);
        await vm.ToggleBreakpointCommand.ExecuteAsync(null);
        Assert.Equal([4], doc.BreakpointLines);
        Assert.False(doc.IsDirty);

        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Alt | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => doc.Text == ScriptWhitespaceFormatterTests.Formatted && vm.StatusText.StartsWith("Formatted", StringComparison.Ordinal));
        Assert.Equal(doc.Text.IndexOf("+ 3", StringComparison.Ordinal), editor.CaretOffset);
        Assert.Equal([4], doc.BreakpointLines);
        Assert.True(doc.IsDirty);
        Assert.Equal(ScriptWhitespaceFormatterTests.Unformatted, await File.ReadAllTextAsync(directory.Script, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-format-document.png", shell.ContentRoot)));

        Press(window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => !doc.IsDirty && doc.Text == ScriptWhitespaceFormatterTests.Unformatted);
        Assert.Equal([4], doc.BreakpointLines);
        Press(window, Key.Y, PhysicalKey.Y, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => doc.IsDirty && doc.Text == ScriptWhitespaceFormatterTests.Formatted);
    }

    [AvaloniaFact]
    public async Task SelectionMenuFormatsOnlyTouchedLinesAndRetainsTheSelectedToken()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        vm.AutoParse = false;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        editor.Text = ScriptWhitespaceFormatterTests.Unformatted;
        Assert.True(view.FocusEditor());
        var start = editor.Text.IndexOf("Station='", StringComparison.Ordinal);
        editor.Select(start, "Station".Length);
        Assert.Equal("Station", editor.SelectedText);
        var format = window.FindControl<MenuItem>("FormatSelectionMenuItem")!;
        var editMenu = window.GetVisualDescendants().OfType<MenuItem>().Single(item => Equals(item.Header, "_Edit"));
        Click(editMenu);
        await UiTestHost.WaitForAsync(() => format.Bounds.Width > 0 && format.IsEffectivelyVisible);
        Click(format);
        var expected = ScriptWhitespaceFormatterTests.Unformatted.Replace("$row=@{Station='North Pier';Signal=($Limit+3)}",
            "    $row = @{ Station = 'North Pier'; Signal = ($Limit + 3) }", StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => editor.Text == expected);
        Assert.Equal("Station", editor.SelectedText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-format-selection.png", shell.ContentRoot)));
    }

    [AvaloniaTheory]
    [InlineData("edit")]
    [InlineData("tab round trip")]
    [InlineData("selection round trip")]
    public async Task PendingFormatIsRetiredRatherThanApplyingToAChangedContext(string change)
    {
        var formatter = new DelayedFormatting();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services => services.AddSingleton<IScriptParseService>(formatter));
        var (window, vm) = (shell.Window, shell.ViewModel);
        vm.AutoParse = false;
        vm.NewDocumentCommand.Execute(null);
        var other = vm.SelectedDocument!;
        vm.NewDocumentCommand.Execute(null);
        var document = vm.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        editor.Text = "$x=1";
        editor.Select(0, 2);
        var pending = view.FormatEditorAsync(selectionOnly: true);
        await UiTestHost.WaitForAsync(() => formatter.Token.CanBeCanceled);
        Assert.Equal(new ScriptFormatSelection(0, 2), formatter.Selection);
        switch (change)
        {
            case "edit": editor.Document.Insert(editor.Document.TextLength, "\n# newer edit"); break;
            case "tab round trip": vm.SelectedDocument = other; vm.SelectedDocument = document; break;
            case "selection round trip": editor.Select(1, 1); editor.Select(0, 2); break;
        }
        Assert.True(formatter.Token.IsCancellationRequested);
        formatter.Reply.SetResult(new(ScriptFormatStatus.Formatted, [new(2, 0, " "), new(3, 0, " ")]));
        await pending;
        Assert.Equal(change == "edit" ? "$x=1\n# newer edit" : "$x=1", document.Text);
        Assert.DoesNotContain("Formatted", vm.StatusText);
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    private static void Click(Control target)
    {
        var root = TopLevel.GetTopLevel(target)!;
        var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    private sealed class DelayedFormatting : IScriptParseService
    {
        private readonly PowerShellScriptParseService _inner = new();
        internal CancellationToken Token { get; private set; }
        internal ScriptFormatSelection? Selection { get; private set; }
        internal TaskCompletionSource<ScriptFormatResult> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ScriptFormatResult> FormatEditorSourceAsync(string source, ScriptFormatSelection? selection, CancellationToken cancellationToken = default)
        {
            Token = cancellationToken;
            Selection = selection;
            return Reply.Task;
        }
        public Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken = default) =>
            _inner.ParseAsync(scriptText, cancellationToken);
        public Task<ScriptDelimiterMatch?> FindDelimiterMatchAsync(string scriptText, int caretOffset, CancellationToken cancellationToken = default) =>
            _inner.FindDelimiterMatchAsync(scriptText, caretOffset, cancellationToken);
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-whitespace-format-");
        public string Root => _root.FullName;
        public string Script => Path.Combine(Root, "Survey.ps1");
        public void Dispose() => _root.Delete(recursive: true);
    }
}
