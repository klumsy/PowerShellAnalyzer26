using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class MethodCompletionAcceptanceUiTests
{
    [AvaloniaTheory]
    [InlineData("[string]::IsNullOr^Empty('') | Out-String # keep", "IsNullOrEmpty", "IsNullOrEmpty(",
        "[string]::IsNullOrEmpty(^'') | Out-String # keep", "editor-method-completion-opener.png")]
    [InlineData("([string]29).Sub^(1) | Out-String # keep", "Sub", "Substring(",
        "([string]29).Substring(^1) | Out-String # keep", null)]
    [InlineData("('abc').Su^ (1) | Out-String # keep", "Su", "Substring(",
        "('abc').Substring(^1) | Out-String # keep", "editor-method-completion-space-opener.png")]
    [InlineData("('abc').Su^\t(1) | Out-String # keep", "Su", "Substring(",
        "('abc').Substring(^1) | Out-String # keep", null)]
    [InlineData("[string]::IsNullOrE^ | Out-String # keep", "IsNullOrE", "IsNullOrEmpty(",
        "[string]::IsNullOrEmpty(^ | Out-String # keep", null)]
    [InlineData("[string]::IsNullOr^('') | Out-String", "IsNullOr", "IsNullOrWhiteSpace(",
        "[string]::IsNullOrWhiteSpace(^'') | Out-String", null)]
    public async Task TabAcceptsAnUnmodifiedNativeMethodRowOnBothSurfaces(
        string marked, string replacedToken, string selectedText, string expectedMarked, string? screenshot)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var (commandBox, popup) = GetCommandControls(shell);

        var (draft, caret) = ReadCaret(marked);
        var (expected, expectedCaret) = ReadCaret(expectedMarked);
        var sdk = await runspace.Session.CompleteAsync(draft, caret, TestContext.Current.CancellationToken);
        var selected = Assert.Single(sdk, item => item.CompletionText == selectedText);
        Assert.Equal(CompletionKind.Method, selected.Kind);
        Assert.Equal(draft.IndexOf(replacedToken, StringComparison.Ordinal), selected.ReplacementIndex);
        Assert.Equal(replacedToken.Length, selected.ReplacementLength);
        var row = sdk.ToList().IndexOf(selected);

        document.Text = draft;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(sdk.Select(item => item.CompletionText), view.VisibleCompletionItems);
        AcceptRowThroughTab(shell, row);
        Assert.Equal(expected, document.Text);
        Assert.Equal(expectedCaret, document.CaretOffset);
        Assert.Equal(expectedCaret, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        await UiTestHost.WaitForAsync(() => view.GetVisualDescendants().OfType<CommandSignatureCard>()
            .Any(card => card.DataContext is CommandSignatureViewModel { IsDotNetMethod: true }));
        if (screenshot is not null)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, screenshot, shell.ContentRoot)));
        }

        Assert.True(commandBox.Focus());
        commandBox.Text = draft;
        commandBox.CaretIndex = caret;
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(sdk, runspace.CommandSuggestions.Select(item => item.Item));
        AcceptRowThroughTab(shell, row);
        Assert.Equal(expected, commandBox.Text);
        Assert.Equal(expectedCaret, commandBox.CaretIndex);
        Assert.Equal(expected, runspace.CommandText);
        Assert.Equal(expectedCaret, runspace.CommandCaretIndex);
        Assert.False(popup.IsOpen);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        await UiTestHost.WaitForAsync(() => workspace.FindControl<Popup>("CommandSignaturePopup")!.IsOpen &&
            workspace.FindControl<CommandSignatureCard>("ReplSignatureCard")!.DataContext is CommandSignatureViewModel { IsDotNetMethod: true });
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task RepairsAMemberInsideAnExpansionWithoutDuplicatingTheCallOnEitherSurface()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var (commandBox, popup) = GetCommandControls(shell);
        var (draft, caret) = ReadCaret("\"Reading: $([math]::Ro^undTypo(4.25, 1)) kW\" # keep");
        var (expected, end) = ReadCaret("\"Reading: $([math]::Round(^4.25, 1)) kW\" # keep");

        document.Text = draft;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("Round("));
        AcceptRowThroughTab(shell, view.VisibleCompletionItems.ToList().IndexOf("Round("));
        await UiTestHost.WaitForAsync(() => document.Text == expected && document.CaretOffset == end);
        await UiTestHost.WaitForAsync(() => view.GetVisualDescendants().OfType<CommandSignatureCard>()
            .Any(card => card.DataContext is CommandSignatureViewModel { IsDotNetMethod: true }));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "member-suffix-interpolation-editor.png", shell.ContentRoot)));

        Assert.True(commandBox.Focus());
        commandBox.Text = draft;
        commandBox.CaretIndex = caret;
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Any(row => row.CompletionText == "Round("));
        var row = Assert.Single(runspace.CommandSuggestions, candidate => candidate.CompletionText == "Round(");
        Assert.NotNull(row.Item.SourceDiskWitness);
        Assert.StartsWith("CLR member on Math", row.Item.ToolTip);
        AcceptRowThroughTab(shell, runspace.CommandSuggestions.ToList().IndexOf(row));
        await UiTestHost.WaitForAsync(() => commandBox.Text == expected && commandBox.CaretIndex == end);
        Assert.Equal(expected, runspace.CommandText);
        Assert.Equal(end, runspace.CommandCaretIndex);
        Assert.False(popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task EditingEitherSurfaceDismissesOldMethodRowsBeforeTheyCanBeAccepted()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var (commandBox, popup) = GetCommandControls(shell);
        const string revised = "'revised'";
        var (draft, caret) = ReadCaret("[string]::IsNullOrE^('')");

        document.Text = draft;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("IsNullOrEmpty("));
        document.Text = revised;
        Assert.False(view.IsCompletionWindowOpen);
        AcceptRowThroughTab(shell, 0);
        Assert.Equal(revised, document.Text.Trim());

        Assert.True(commandBox.Focus());
        commandBox.Text = draft;
        commandBox.CaretIndex = caret;
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen &&
            runspace.CommandSuggestions.Any(item => item.CompletionText == "IsNullOrEmpty("));
        commandBox.Text = revised;
        commandBox.CaretIndex = revised.Length;
        Assert.Null(shell.ViewModel.ApplySelectedCommandSuggestion(commandBox.CaretIndex));
        Assert.False(popup.IsOpen);
        AcceptRowThroughTab(shell, 0);
        Assert.Equal(revised, commandBox.Text);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task CommandAcceptanceDoesNotApplyAfterTheDraftWasEditedAndRestored()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var supplied = new PendingReceiverWitness();
        const string draft = "[math]::RoundTypo(4.25)";
        const int caret = 10;
        const int start = 8;
        var suggestion = new CompletionSuggestionViewModel(new CompletionItem("Round(", "Round", "Verified receiver", start, 9,
            CompletionKind.Method) { SourceDiskWitness = supplied });
        runspace.CommandText = draft;
        runspace.CommandCaretIndex = caret;
        runspace.CommandSuggestions = [suggestion];
        runspace.SelectedCommandSuggestion = suggestion;
        Assert.Null(shell.ViewModel.ApplySelectedCommandSuggestion(caret));
        var pending = shell.ViewModel.ApplySelectedCommandSuggestionAsync(caret, () => true);
        await supplied.Started.Task.WaitAsync(TestContext.Current.CancellationToken);

        runspace.CommandText = "'temporary draft'";
        runspace.CommandText = draft;
        runspace.CommandCaretIndex = caret;
        runspace.CommandSuggestions = [suggestion];
        runspace.SelectedCommandSuggestion = suggestion;
        supplied.Reply.SetResult(true);

        Assert.Null(await pending);
        Assert.Equal(draft, runspace.CommandText);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task EnterDoesNotRunTheDraftWhileTabIsVerifyingItsReceiver()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var (commandBox, popup) = GetCommandControls(shell);
        var (draft, caret) = ReadCaret("[math]::Ro^undTypo(4.25)");
        Assert.True(commandBox.Focus());
        commandBox.Text = draft;
        commandBox.CaretIndex = caret;
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Any(row => row.CompletionText == "Round("));

        var held = new PendingReceiverWitness();
        var real = Assert.Single(runspace.CommandSuggestions, row => row.CompletionText == "Round(");
        var staged = new CompletionSuggestionViewModel(real.Item with { SourceDiskWitness = held });
        runspace.CommandSuggestions = [staged];
        runspace.SelectedCommandSuggestion = staged;
        await UiTestHost.WaitForAsync(() => popup.IsOpen && ReferenceEquals(runspace.SelectedCommandSuggestion, staged));
        AcceptRowThroughTab(shell, 0);
        await held.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(draft, commandBox.Text);
            Assert.False(runspace.IsBusy);
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        }
        finally { held.Reply.TrySetResult(true); }

        await UiTestHost.WaitForAsync(() => commandBox.Text == "[math]::Round(4.25)");
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private sealed class PendingReceiverWitness : IDefinitionDiskWitness
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> IsCurrentAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            return Reply.Task.WaitAsync(cancellationToken);
        }
    }

    private static (string Text, int Caret) ReadCaret(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    private static (TextBox CommandBox, Popup Popup) GetCommandControls(UiShellHandle shell)
    {
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        return (workspace.FindControl<TextBox>("CommandBox")!, workspace.FindControl<Popup>("CommandSuggestionPopup")!);
    }

    private static void RequestCompletion(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);

    private static void AcceptRowThroughTab(UiShellHandle shell, int row)
    {
        for (var index = 0; index < row; index++)
        {
            shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
    }
}
