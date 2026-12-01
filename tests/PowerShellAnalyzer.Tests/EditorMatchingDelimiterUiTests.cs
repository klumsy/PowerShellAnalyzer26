using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorMatchingDelimiterUiTests
{
    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public async Task ShortcutRevealsFoldedMateAndCanNavigateBackWithoutExecuting(RawInputModifiers modifier)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = shell.ViewModel.SelectedDocument!;
        const string source = "function Show-Survey {\n    @{ Area = 'North'; Samples = @(1, 2, 3) }\n}\n";
        document.Text = source;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        var folds = Assert.Single(editor.TextArea.LeftMargins.OfType<FoldingMargin>()).FoldingManager;
        await UiTestHost.WaitForAsync(() => editor.Text == source && folds.AllFoldings.Any());
        var fold = Assert.Single(folds.AllFoldings);
        var opening = source.IndexOf('{');
        var closing = source.LastIndexOf('}');
        editor.CaretOffset = opening;
        fold.IsFolded = true;
        Assert.True(editor.TextArea.Focus());
        Press(shell.Window, Key.Oem5, PhysicalKey.Backslash, modifier);
        await UiTestHost.WaitForAsync(() => editor.CaretOffset == closing);
        Assert.False(fold.IsFolded);
        Press(shell.Window, Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.CaretOffset == opening);
        Assert.Equal(source, document.Text);
        Assert.True(document.IsDirty);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchMenuSelectsThePowerShellPairInEitherDirectionWithAutoParseOff(bool fromOpening)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.ViewModel.AutoParse = false;
        const string source = "#region @1 Survey report\n$survey = @{\n    Name = 'Harbor'; Markers = @('}', ']')\n    Samples = @(16, 20, 31)\n}\n#endregion\n";
        shell.ViewModel.SelectedDocument!.Text = source;
        var window = shell.Window;
        window.Width = 960;
        window.Height = 640;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        var start = source.IndexOf("@{", StringComparison.Ordinal);
        var end = source.LastIndexOf('}');
        editor.CaretOffset = fromOpening ? start + 1 : end;
        Assert.True(editor.TextArea.Focus());
        var search = window.FindControl<MenuItem>("WorkbenchSearchMenu")!;
        Click(window, search);
        var action = Assert.Single(search.Items.OfType<MenuItem>(), item => Equals(item.Header, "Select Matching Delimiters"));
        await UiTestHost.WaitForAsync(() => search.IsSubMenuOpen && action.Bounds.Width > 0 && TopLevel.GetTopLevel(action) is not null);
        Click(TopLevel.GetTopLevel(action)!, action);
        await UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused && editor.SelectedText == source[start..(end + 1)]);
        Assert.Equal(fromOpening ? end + 1 : start, editor.CaretOffset);
        Assert.Equal(source, editor.Text);
        if (fromOpening)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-matching-delimiters.png", shell.ContentRoot)));
        }
    }

    [AvaloniaTheory]
    [InlineData("caret")]
    [InlineData("edit")]
    [InlineData("escape")]
    [InlineData("tab")]
    public async Task CanceledReplyDoesNotNavigateEvenIfTheOriginalCaretAndTextReturn(string action)
    {
        var parser = new DelayedParser();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices:
            services => services.AddSingleton<IScriptParseService>(parser));
        var document = shell.ViewModel.SelectedDocument!;
        const string source = "@{ Area = 'Coast' }";
        document.Text = source;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        await UiTestHost.WaitForAsync(() => editor.Text == source);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = 0;
        var editorView = editor.FindAncestorOfType<DocumentEditorView>()!;
        var pending = editorView.NavigateMatchingDelimiterAsync(select: false);
        Assert.False(pending.IsCompleted);
        if (action == "caret")
        {
            editor.CaretOffset = 1;
            editor.CaretOffset = 0;
        }
        else if (action == "edit")
        {
            editor.Document.Insert(source.Length, " ");
            editor.Document.Remove(source.Length, 1);
        }
        else if (action == "escape")
        {
            Press(shell.Window, Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
        }
        else
        {
            shell.ViewModel.NewDocumentCommand.Execute(null);
            Assert.NotSame(document, shell.ViewModel.SelectedDocument);
            shell.ViewModel.SelectedDocument = document;
        }
        Assert.True(parser.Token.IsCancellationRequested);
        parser.Reply.SetResult(new(0, source.Length - 1, source.Length, true));
        await pending;
        Assert.Equal(0, document.CaretOffset);
        Assert.Equal(source, document.Text);
    }

    private sealed class DelayedParser : IScriptParseService
    {
        public CancellationToken Token { get; private set; }
        public TaskCompletionSource<ScriptDelimiterMatch?> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken) =>
            Task.FromResult(new ScriptParseResult([], [], false));

        public Task<ScriptDelimiterMatch?> FindDelimiterMatchAsync(string scriptText, int caretOffset, CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            return Reply.Task;
        }
    }

    private static void Press(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }

    private static void Click(TopLevel window, Control control)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(center);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }
}
