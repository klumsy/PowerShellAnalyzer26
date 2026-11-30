using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class SdkCompletionFamilyUiTests
{
    [AvaloniaTheory]
    [MemberData(nameof(SdkCompletionFamilyTests.BuiltInFamilies), MemberType = typeof(SdkCompletionFamilyTests))]
    public async Task AcceptsSdkCandidatesOnEditorAndRepl(
        string before, string token, string after, CompletionKind kind, string[] expected)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var acceptedIndex = kind == CompletionKind.Keyword ? 2 : expected.Length - 1;

        await AcceptOnBothSurfacesAsync(shell, before, token, after, expected, acceptedIndex,
            matches => Assert.All(matches, item => Assert.Equal(kind, item.Kind)));
    }

    [AvaloniaFact]
    public async Task AcceptsQualifiedPathWithSpacesAndPreservesTheRestOfTheLine()
    {
        using var fixture = new QualifiedFileSystemCompletionFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var native = await shell.ViewModel.GetEditorCompletionsAsync(fixture.Draft, fixture.Caret, TestContext.Current.CancellationToken);
        fixture.AssertMatches(native);
        var expected = native.Select(item => item.CompletionText).ToArray();

        await AcceptOnBothSurfacesAsync(shell, QualifiedFileSystemCompletionFixture.Before, fixture.Token,
            QualifiedFileSystemCompletionFixture.After, expected,
            Array.IndexOf(expected, fixture.QualifiedPath(QualifiedFileSystemCompletionFixture.FolderName)), fixture.AssertMatches);
    }

    [AvaloniaFact]
    public async Task ExecutedReplCommandsBecomeSdkHistoryCandidatesWithoutRunningOnAcceptance()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (commandBox, _) = GetCommandControls(shell.Window);
        const string older = "  'PsaSdkUiHistory older'  ";
        const string newer = "'PsaSdkUiHistory newer'";
        foreach (var command in new[] { older, newer })
        {
            SetCommandDraft(commandBox, command, command.Length);
            Press(shell.Window, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy &&
                runspace.TranscriptBlocks.Any(block => block.CommandText == command.TrimEnd()));
        }

        await AcceptOnBothSurfacesAsync(shell, "", "#PsaSdkUiHistory", "", [newer, older], acceptedIndex: 1,
            matches => Assert.All(matches, item =>
            {
                Assert.Equal(CompletionKind.History, item.Kind);
                Assert.Equal(item.CompletionText, item.ToolTip);
            }));
    }

    [AvaloniaFact]
    public async Task AcceptsDscDynamicKeywordOnBothSurfacesWhenSupported()
    {
        DscCompletionFixture.RequireSupportedParser();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var native = await shell.ViewModel.GetEditorCompletionsAsync(DscCompletionFixture.Draft, DscCompletionFixture.Caret,
            TestContext.Current.CancellationToken);
        var expected = native.Select(item => item.CompletionText).ToArray();
        Assert.Contains("Node", expected);

        await AcceptOnBothSurfacesAsync(shell, DscCompletionFixture.Before, DscCompletionFixture.Token, DscCompletionFixture.After,
            expected, Array.IndexOf(expected, "Node"),
            matches => Assert.Equal(CompletionKind.DynamicKeyword, Assert.Single(matches, item => item.CompletionText == "Node").Kind));
    }

    [AvaloniaFact]
    public async Task FocusShortcutsRouteCompletionAndAcceptanceToTheFocusedDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        const string editorDraft = "[System.UriBuil]::new()";
        const string replDraft = "Get-Item Variable::PSVers | Out-String";
        document.Text = editorDraft;
        document.CaretOffset = editorDraft.IndexOf(']');
        SetCommandDraft(commandBox, replDraft, "Get-Item Variable::PSVers".Length);

        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.False(editorView.IsCompletionWindowOpen);
        Assert.Equal("Variable::PSVersionTable", Assert.Single(runspace.CommandSuggestions).CompletionText);

        Press(shell.Window, Key.E, PhysicalKey.E, RawInputModifiers.Control);
        Assert.True(editor.TextArea.IsFocused);
        Assert.False(popup.IsOpen);
        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(["System.UriBuilder"], editorView.VisibleCompletionItems);

        Press(shell.Window, Key.P, PhysicalKey.P, RawInputModifiers.Control);
        Assert.True(commandBox.IsFocused);
        Assert.False(editorView.IsCompletionWindowOpen);
        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("Get-Item Variable::PSVersionTable | Out-String", commandBox.Text);
        Assert.Equal(editorDraft, document.Text);

        Press(shell.Window, Key.E, PhysicalKey.E, RawInputModifiers.Control);
        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("[System.UriBuilder]::new()", document.Text);
        Assert.Equal("Get-Item Variable::PSVersionTable | Out-String", commandBox.Text);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static async Task AcceptOnBothSurfacesAsync(
        UiShellHandle shell, string before, string token, string after, string[] expected, int acceptedIndex,
        Action<IReadOnlyList<CompletionItem>> assertMatches)
    {
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var transcriptCount = runspace.TranscriptBlocks.Count(block => block.HasCommandText);
        var draft = before + token + after;
        var caret = before.Length + token.Length;
        var insertion = before + expected[acceptedIndex];

        const string header = "# untouched\n";
        document.Text = header + draft;
        document.CaretOffset = header.Length + caret;
        editorView.FocusEditor();
        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(expected, editorView.VisibleCompletionItems);
        Assert.Equal(header + draft, document.Text);
        SelectCandidate(shell.Window, acceptedIndex);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(header + insertion + after, document.Text);
        Assert.Equal(header.Length + insertion.Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);

        SetCommandDraft(commandBox, draft, caret);
        RequestCompletion(shell.Window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        var matches = runspace.CommandSuggestions.Select(item => item.Item).ToArray();
        Assert.Equal(expected, matches.Select(item => item.CompletionText));
        Assert.All(matches, item =>
        {
            Assert.Equal(before.Length, item.ReplacementIndex);
            Assert.Equal(token.Length, item.ReplacementLength);
        });
        assertMatches(matches);
        Assert.Equal(draft, commandBox.Text);
        SelectCandidate(shell.Window, acceptedIndex);
        if (acceptedIndex == 0)
        {
            Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        }
        else
        {
            Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        }
        Assert.Equal(insertion + after, commandBox.Text);
        Assert.Equal(insertion.Length, commandBox.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count(block => block.HasCommandText));
    }

    private static (TextBox, Popup) GetCommandControls(MainWindow window)
    {
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        return (workspace.FindControl<TextBox>("CommandBox")!, workspace.FindControl<Popup>("CommandSuggestionPopup")!);
    }

    private static void SetCommandDraft(TextBox commandBox, string text, int caret)
    {
        commandBox.Focus();
        commandBox.Text = text;
        commandBox.CaretIndex = caret;
    }

    private static void SelectCandidate(Window window, int index)
    {
        for (var i = 0; i < index; i++)
        {
            Press(window, Key.Down, PhysicalKey.ArrowDown);
        }
    }

    private static void RequestCompletion(Window window) =>
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);

    private static void Press(Window window, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None) => window.KeyPress(key, modifiers, physicalKey, null);
}
