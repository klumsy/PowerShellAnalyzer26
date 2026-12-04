using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class FunctionHelpScaffoldUiTests
{
    private const string Source = """
        ### <summary>Legacy comment, left unchanged.</summary>
        function Get-Widget {
            [CmdletBinding()]
            param([string]$Name, [switch]$Force)
            Write-Output $Name
        }
        """;

    [AvaloniaFact]
    public async Task KeyboardScaffoldSelectsTheSynopsisAndUndoesInOneStep()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        document.Text = Source;
        document.CaretOffset = Source.IndexOf("Get-Widget", StringComparison.Ordinal);
        Assert.True(editorView.FocusEditor());

        Scaffold(shell);
        await UiTestHost.WaitForAsync(() => editor.SelectedText == "Describe what this function does.");
        Assert.Contains(".PARAMETER Name", document.Text);
        Assert.Contains(".PARAMETER Force", document.Text);
        Assert.StartsWith("### <summary>Legacy comment, left unchanged.</summary>", document.Text);
        Assert.True(document.IsDirty);
        Assert.True(editor.TextArea.IsFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "function-help-scaffold.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
        Assert.Equal(Source, document.Text);

        // The scaffold leaves normal PowerShell help completion available in the same block.
        editor.CaretOffset = Source.IndexOf("Get-Widget", StringComparison.Ordinal);
        Scaffold(shell, RawInputModifiers.Meta);
        await UiTestHost.WaitForAsync(() => editor.SelectedText == "Describe what this function does.");
        shell.Window.KeyTextInput("Finds a widget by name.");
        Assert.Contains("Finds a widget by name.", document.Text);
        Assert.DoesNotContain("Describe what this function does.", document.Text);
        editor.CaretOffset = editor.Text.IndexOf(".DESCRIPTION", StringComparison.Ordinal) + 1;
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Contains("DESCRIPTION", editorView.VisibleCompletionItems);
        shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(editorView.IsCompletionWindowOpen);
    }

    [AvaloniaFact]
    public async Task ShortcutDoesNotTreatTripleHashCommentsOrTheCommandBarAsAFunctionTarget()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        document.Text = "function Get-Widget {\n    ###\n}\n";
        document.CaretOffset = document.Text.IndexOf("###", StringComparison.Ordinal) + 3;
        Assert.True(editorView.FocusEditor());
        var declined = false;
        shell.ViewModel.PropertyChanged += (_, e) =>
        {
            declined |= e.PropertyName == nameof(shell.ViewModel.StatusText) &&
                shell.ViewModel.StatusText.StartsWith("No help inserted", StringComparison.Ordinal);
        };
        Scaffold(shell);
        await UiTestHost.WaitForAsync(() => declined);
        shell.Window.KeyTextInput("<");
        Assert.Equal("function Get-Widget {\n    ###<\n}\n", document.Text);
        Assert.False(editorView.IsCompletionWindowOpen);

        var commandBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        Assert.True(commandBox.Focus());
        Scaffold(shell);
        Assert.True(commandBox.IsFocused);
        Assert.Equal("function Get-Widget {\n    ###<\n}\n", document.Text);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DelayedScaffoldCannotEditAfterMovingCaretOrSwitchingTabs(bool script, bool switchTab)
    {
        var service = new DelayedScaffold();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<ICommentHelpScaffoldService>(service));
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        document.Text = Source;
        document.CaretOffset = Source.IndexOf("Get-Widget", StringComparison.Ordinal);
        Assert.True(view.FocusEditor());

        var request = view.InsertCommentHelpAsync(script);
        var token = await service.Request.WaitAsync(TestContext.Current.CancellationToken);
        if (switchTab)
        {
            shell.ViewModel.NewDocumentCommand.Execute(null);
            Assert.NotSame(document, shell.ViewModel.SelectedDocument);
        }
        else
        {
            var oldCaret = editor.CaretOffset;
            editor.CaretOffset++;
            editor.CaretOffset = oldCaret;
        }

        service.Reply(new CommentHelpScaffold(0, "stale", 0, 5));
        await request;
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(Source, document.Text);
        if (switchTab)
        {
            Assert.Empty(shell.ViewModel.SelectedDocument!.Text);
        }
    }

    private static void Scaffold(UiShellHandle shell, RawInputModifiers modifier = RawInputModifiers.Control) =>
        shell.Window.KeyPress(Key.D, modifier | RawInputModifiers.Shift, PhysicalKey.D, null);

    private sealed class DelayedScaffold : ICommentHelpScaffoldService
    {
        private readonly TaskCompletionSource<CancellationToken> _request = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<CommentHelpScaffold?> _reply = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<CancellationToken> Request => _request.Task;

        public Task<CommentHelpScaffold?> CreateAsync(string source, int caret, CancellationToken cancellationToken)
        {
            _request.SetResult(cancellationToken);
            return _reply.Task;
        }

        public Task<CommentHelpScaffold?> CreateScriptAsync(string source, CancellationToken cancellationToken) =>
            CreateAsync(source, 0, cancellationToken);

        public void Reply(CommentHelpScaffold edit) => _reply.SetResult(edit);
    }
}
