using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class CompletionCaretBoundaryUiTests
{
    private const string Before = "Get-Item -LiteralPath:";
    private const string After = " | Out-String # keep";

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoesNotOfferProviderRowsForATargetAheadOfTheCaret(bool inEditor)
    {
        using var fixture = new QualifiedFileSystemCompletionFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var caret = "Get-Item -Lit".Length;
        var draft = Before + fixture.Token + After;
        var sdk = await runspace.Session.CompleteAsync(draft, caret, TestContext.Current.CancellationToken);
        Assert.NotEmpty(sdk);
        Assert.All(sdk, item =>
        {
            Assert.Equal(Before.Length, item.ReplacementIndex);
            Assert.Equal(0, item.ReplacementLength);
            Assert.True(item.Kind is CompletionKind.ProviderItem or CompletionKind.ProviderContainer);
        });

        if (inEditor)
        {
            var document = Assert.Single(shell.ViewModel.Documents);
            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
            document.Text = draft;
            document.CaretOffset = caret;
            Assert.True(view.FocusEditor());
            await view.ShowCompletionForTestingAsync();
            var opened = view.IsCompletionWindowOpen;
            if (opened)
            {
                SelectAndAccept(shell, 0);
                shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
            Assert.Equal(draft, document.Text);
            Assert.Equal(caret, document.CaretOffset);
            Assert.False(opened);
        }
        else
        {
            var (command, popup) = GetCommandControls(shell);
            SetCommandDraft(command, draft, caret);
            await shell.ViewModel.ForceRefreshCommandSuggestionsAsync();
            Assert.Null(shell.ViewModel.ApplySelectedCommandSuggestion(caret));
            Assert.Empty(runspace.CommandSuggestions);
            Assert.False(popup.IsOpen);
            Assert.Equal(draft, command.Text);
            Assert.Equal(caret, command.CaretIndex);
        }
    }

    [AvaloniaFact]
    public async Task TabAcceptsAQuotedColonAttachedProviderValueOnBothSurfaces()
    {
        using var fixture = new QualifiedFileSystemCompletionFixture();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var (command, popup) = GetCommandControls(shell);
        var draft = Before + fixture.Token + After;
        var caret = Before.Length + fixture.Token.Length - 1;
        var sdk = await runspace.Session.CompleteAsync(draft, caret, TestContext.Current.CancellationToken);
        Assert.Equal(2, sdk.Count);
        Assert.All(sdk, item =>
        {
            Assert.Equal(Before.Length, item.ReplacementIndex);
            Assert.Equal(fixture.Token.Length, item.ReplacementLength);
        });
        var file = Assert.Single(sdk, item => item.ListItemText == QualifiedFileSystemCompletionFixture.FileName);
        Assert.Equal(CompletionKind.ProviderItem, file.Kind);
        Assert.Equal(fixture.QualifiedPath(QualifiedFileSystemCompletionFixture.FileName), file.CompletionText);
        var expected = Before + file.CompletionText + After;
        var expectedCaret = Before.Length + file.CompletionText.Length;
        var row = sdk.ToList().IndexOf(file);

        document.Text = draft;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(sdk.Select(item => item.CompletionText), view.VisibleCompletionItems);
        SelectAndAccept(shell, row);
        Assert.Equal(expected, document.Text);
        Assert.Equal(expectedCaret, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);

        SetCommandDraft(command, draft, caret);
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(sdk, runspace.CommandSuggestions.Select(item => item.Item));
        SelectAndAccept(shell, row);
        Assert.Equal(expected, command.Text);
        Assert.Equal(expectedCaret, command.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaTheory]
    [InlineData("Get-Command -CommandType Alias,^Function | Out-String", "Cmdlet", true)]
    [InlineData("Get-Command -CommandType:Alias, ^'Function' | Out-String", "Cmdlet", false)]
    [InlineData("Get-ChildItem | Select-Object -Property Name,^FullName | Out-String", "Extension", true)]
    [InlineData("Get-Command -CommandType ^Function | Out-String", "Cmdlet", true)]
    [InlineData("Get-Command -CommandType:^'Function' | Out-String", "Cmdlet", false)]
    public async Task TabDoesNotGlueAZeroWidthSuggestionToAnExistingValue(string marked, string offered, bool inEditor)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var caret = marked.IndexOf('^');
        var draft = marked.Remove(caret, 1);
        var sdk = await runspace.Session.CompleteAsync(draft, caret, TestContext.Current.CancellationToken);
        var raw = Assert.Single(sdk, item => item.CompletionText == offered);
        Assert.Equal(caret, raw.ReplacementIndex);
        Assert.Equal(0, raw.ReplacementLength);

        if (inEditor)
        {
            var document = Assert.Single(shell.ViewModel.Documents);
            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
            document.Text = draft;
            document.CaretOffset = caret;
            Assert.True(view.FocusEditor());
            await view.ShowCompletionForTestingAsync();
            var opened = view.IsCompletionWindowOpen;
            if (opened)
            {
                SelectAndAccept(shell, sdk.ToList().IndexOf(raw));
                shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
            Assert.Equal(draft, document.Text);
            Assert.Equal(caret, document.CaretOffset);
            Assert.False(opened);
        }
        else
        {
            var (command, popup) = GetCommandControls(shell);
            SetCommandDraft(command, draft, caret);
            await shell.ViewModel.ForceRefreshCommandSuggestionsAsync();
            if (popup.IsOpen)
            {
                SelectAndAccept(shell, sdk.ToList().IndexOf(raw));
            }
            Assert.Equal(draft, command.Text);
            Assert.Equal(caret, command.CaretIndex);
            Assert.Empty(runspace.CommandSuggestions);
            Assert.False(popup.IsOpen);
        }
    }

    [AvaloniaTheory]
    [InlineData("Get-Command -CommandType Alias,^ | Out-String # keep", "Cmdlet", 0, true)]
    [InlineData("Get-Command -CommandType Alias,Fu^nction | Out-String # keep", "Function", 8, false)]
    public async Task TabStillAcceptsAnEmptyArraySlotAndAnExistingValueFromInsideItsToken(
        string marked, string selected, int replacementLength, bool capture)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var (command, popup) = GetCommandControls(shell);
        var caret = marked.IndexOf('^');
        var draft = marked.Remove(caret, 1);
        var sdk = await runspace.Session.CompleteAsync(draft, caret, TestContext.Current.CancellationToken);
        var candidate = Assert.Single(sdk, item => item.CompletionText == selected);
        Assert.Equal(CompletionKind.ParameterValue, candidate.Kind);
        var start = "Get-Command -CommandType Alias,".Length;
        Assert.Equal(start, candidate.ReplacementIndex);
        Assert.Equal(replacementLength, candidate.ReplacementLength);
        var expected = draft.Remove(start, replacementLength).Insert(start, selected);
        var expectedCaret = start + selected.Length;
        var row = sdk.ToList().IndexOf(candidate);

        document.Text = draft;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(sdk.Select(item => item.CompletionText), view.VisibleCompletionItems);
        SelectAndAccept(shell, row);
        Assert.Equal(expected, document.Text);
        Assert.Equal(expectedCaret, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        if (capture)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-array-value-boundary.png", shell.ContentRoot)));
        }

        SetCommandDraft(command, draft, caret);
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(sdk, runspace.CommandSuggestions.Select(item => item.Item));
        SelectAndAccept(shell, row);
        Assert.Equal(expected, command.Text);
        Assert.Equal(expectedCaret, command.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static (TextBox CommandBox, Popup Popup) GetCommandControls(UiShellHandle shell)
    {
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        return (workspace.FindControl<TextBox>("CommandBox")!, workspace.FindControl<Popup>("CommandSuggestionPopup")!);
    }

    private static void SetCommandDraft(TextBox command, string draft, int caret)
    {
        Assert.True(command.Focus());
        command.Text = draft;
        command.CaretIndex = caret;
    }

    private static void RequestCompletion(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);

    private static void SelectAndAccept(UiShellHandle shell, int row)
    {
        for (var index = 0; index < row; index++)
        {
            shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
    }
}
