using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorCommentHelpUiTests
{
    private const string Function = "function Get-PsaCommentHelp { param([string]$Widget) }";

    [AvaloniaTheory]
    [InlineData("<#\n ")]
    [InlineData("# ")]
    public async Task TypingDotAndKeywordRefreshesSuggestionsAndEscapeLeavesTheDraft(string before)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        document.Text = before;
        document.CaretOffset = before.Length;
        editorView.FocusEditor();

        shell.Window.KeyTextInput(".");
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Contains("SYNOPSIS", editorView.VisibleCompletionItems);
        Assert.Contains("PARAMETER", editorView.VisibleCompletionItems);
        shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(editorView.IsCompletionWindowOpen);
        Assert.Equal(before + ".", document.Text);

        foreach (var input in new[] { "s", "y", "n" })
        {
            shell.Window.KeyTextInput(input);
        }

        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(["SYNOPSIS"], editorView.VisibleCompletionItems);
        Assert.Equal(before + ".syn", document.Text);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(before + ".SYNOPSIS", document.Text);
        Assert.Equal(document.Text.Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);
    }

    [AvaloniaTheory]
    [InlineData("<#\n  .", "sy", "n", "opsis", " keep this", "SYNOPSIS", Key.Enter)]
    [InlineData("<#\n  .pArAmEtEr", "", " ", "", "", " Widget", Key.Tab)]
    [InlineData("<#\n  .PARAMETER ", "W", "i", "dget", "", "Widget", Key.Enter)]
    [InlineData("  ##\t.", "sy", "n", "opsis", " keep this", "SYNOPSIS", Key.Enter)]
    [InlineData("# .pArAmEtEr", "", " ", "", "  ", " Widget", Key.Tab)]
    [InlineData("# .PARAMETER ", "W", "i", "dget", " keep this", "Widget", Key.Enter)]
    public async Task AcceptsOnlyTheCompletionSpanAndLeavesTheCaretBeforeTheSuffix(
        string before, string partial, string input, string replacedTail, string untouched, string insertion, Key key)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        var suffix = untouched + (before.StartsWith("<#", StringComparison.Ordinal) ? "\n#>\n" : "\n") +
            Function + "\n# Leave this line alone";
        document.Text = before + partial + replacedTail + suffix;
        document.CaretOffset = before.Length + partial.Length;
        editorView.FocusEditor();

        shell.Window.KeyTextInput(input);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal([insertion.TrimStart()], editorView.VisibleCompletionItems);
        Assert.Equal(before + partial + input + replacedTail + suffix, document.Text);

        shell.Window.KeyPress(key, RawInputModifiers.None, key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Tab, null);
        Assert.Equal(before + insertion + suffix, document.Text);
        Assert.Equal(before.Length + insertion.Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);
    }

    [AvaloniaFact]
    public async Task CompletedLineCommentsFromKeyboardAreConsumedByGetHelp()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        const string before = "# A separate comment\r\n\r\n  ## .";
        const string synopsis = "A keyboard-completed help synopsis.";
        const string description = "A keyboard-completed help parameter description.";
        const string between = "  \r\n  ## " + synopsis + "\r\n  ## .PARAMETER ";
        const string suffix = "\t\r\n  ## " + description + "\r\n" + Function;
        document.Text = before + "synopsis" + between + "wiDget" + suffix;
        document.CaretOffset = before.Length + 3;
        editorView.FocusEditor();

        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(["SYNOPSIS"], editorView.VisibleCompletionItems);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(before + "SYNOPSIS" + between + "wiDget" + suffix, document.Text);
        Assert.Equal((before + "SYNOPSIS").Length, editor.CaretOffset);

        var parameter = (before + "SYNOPSIS" + between).Length;
        editor.CaretOffset = parameter + "wi".Length;
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(["Widget"], editorView.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "line-comment-help-completion.png", shell.ContentRoot)));
        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(before + "SYNOPSIS" + between + "Widget" + suffix, document.Text);
        Assert.Equal(parameter + "Widget".Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);

        var cancellationToken = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("keyboard-line-comment-help");
        var events = await session.ExecuteAsync(new ExecutionRequest(
            document.Text + "\r\nGet-Help Get-PsaCommentHelp -Full | Out-String"), cancellationToken);
        var finished = new List<ExecutionSummary>();
        await foreach (var item in events.ReadAllAsync(cancellationToken))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                finished.Add(completed.Summary);
            }
        }

        var result = Assert.Single(finished);
        Assert.Empty(result.Errors);
        var help = Assert.IsType<string>(Assert.Single(result.OutputObjects));
        Assert.Contains(synopsis, help);
        Assert.Contains(description, help);
    }

    [AvaloniaFact]
    public async Task HelpLikeTextOutsideHelpDirectivePositionsDoesNotOpenSuggestions()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        foreach (var (before, after) in new[]
        {
            ("#Get-Proce", "\n" + Function),
            ("# Ordinary prose mentions .sy", "\n" + Function),
            ("# Ordinary prose\n# .sy", "\n" + Function),
            ("# .file", "\n" + Function),
            ("Write-Output 'first' # .sy", "\n" + Function),
            ("Write-Output 'first'\n# .sy", "\nWrite-Output 'last'"),
            ("function Get-Test {\n  Write-Output 'first'\n  # .sy", "\n  Write-Output 'last'\n}"),
            ("# .PARAMETER Widget prose .sy", "\n" + Function),
            ("Write-Output @\"\n# .sy", "\n\"@"),
            ("\"$(\n# .sy", "\n1)\""),
            ("<#\n  Prose mentions .sy", "\n#>\n" + Function),
            ("<#\n  .SYNOPSIS\n  Some prose .sy", "\n#>\n" + Function),
            ("<#\n  .PARAMETER Widget Some prose .sy", "\n#>\n" + Function),
            ("Write-Output '<#\n .sy", "\n#>'"),
            ("Write-Output @\"\n<#\n .sy", "\n#>\n\"@"),
            ("\"$(<#\n .sy", "\n#>\n1)\"")
        })
        {
            document.Text = before + after;
            document.CaretOffset = before.Length;
            editorView.FocusEditor();
            shell.Window.KeyTextInput("n");
            await Task.Delay(250, TestContext.Current.CancellationToken);
            Assert.Equal(before + "n" + after, document.Text);
            Assert.False(editorView.IsCompletionWindowOpen, $"Opened after typing in '{before}|{after}'.");
        }
    }

    [AvaloniaFact]
    public async Task RunspaceCommandDoesNotOfferLineCommentHelp()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var commandBox = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        commandBox.Focus();
        foreach (var (prefix, input) in new[] { ("# .sy", "n"), ("# .PARAMETER", " ") })
        {
            commandBox.Text = prefix;
            commandBox.CaretIndex = prefix.Length;
            shell.Window.KeyTextInput(input);
            await Task.Delay(250, TestContext.Current.CancellationToken);
            Assert.False(popup.IsOpen);

            shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
            await shell.ViewModel.ForceRefreshCommandSuggestionsAsync(TestContext.Current.CancellationToken);
            Assert.Empty(Assert.Single(shell.ViewModel.Runspaces).CommandSuggestions);
            Assert.False(popup.IsOpen);
            Assert.Equal(prefix + input, commandBox.Text);
        }
    }
}
