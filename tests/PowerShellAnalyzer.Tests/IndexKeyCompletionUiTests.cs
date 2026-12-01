using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class IndexKeyCompletionUiTests
{
    private const string Receiver = "$stationMap";
    private const string Suffix = "] | Out-Null # keep";
    private static readonly string[] Keys = ["'North station'", "'O''Brien'", "'D\u2019\u2019Arcy'", "'$(1+1)'", "'Region'"];

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpeningIndexOffersRealKeysAndTabPreservesTheDraft(bool commandBar)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var owner = shell.ViewModel;
        var runspace = Assert.Single(owner.Runspaces);
        var token = TestContext.Current.CancellationToken;
        await SeedAsync(runspace.Session, token);
        var caret = Receiver.Length + 1;
        var draft = Receiver + "[" + Suffix;
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        var popup = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(window).FindControl<Popup>("CommandSuggestionPopup")!;

        if (commandBar)
        {
            command.Text = Receiver + Suffix;
            command.CaretIndex = Receiver.Length;
            Assert.True(command.Focus());
            await UiTestHost.WaitForAsync(() => !owner.IsCommandCompletionRefreshPending);
        }
        else
        {
            editor.Text = Receiver + Suffix;
            editor.CaretOffset = Receiver.Length;
            Assert.True(editorView.FocusEditor());
        }

        window.KeyTextInput("[");
        Assert.Equal(draft, Text());
        Assert.Equal(caret, Caret());
        await UiTestHost.WaitForAsync(() => commandBar ? popup.IsOpen && !owner.IsCommandCompletionRefreshPending : editorView.IsCompletionWindowOpen);
        Assert.Equal(Keys, commandBar ? runspace.CommandSuggestions.Select(item => item.CompletionText) : editorView.VisibleCompletionItems);

        Press(window, Key.Down, PhysicalKey.ArrowDown);
        var selected = commandBar ? runspace.SelectedCommandSuggestion :
            UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window).DataContext as CompletionSuggestionViewModel;
        var item = Assert.IsType<CompletionItem>(selected?.Item);
        Assert.Equal(("O'Brien", Keys[1], caret, 0, CompletionKind.Property),
            (item.ListItemText, item.CompletionText, item.ReplacementIndex, item.ReplacementLength, item.Kind));
        if (!commandBar && Environment.GetEnvironmentVariable("PSA_INDEX_COMPLETION_ARTIFACT_ROOT") is { Length: > 0 } root)
        {
            await UiTestHost.CaptureAsync(window, "editor-index-key-completion.png", root);
        }

        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(Receiver + "[" + Keys[1] + Suffix, Text());
        Assert.Equal(caret + Keys[1].Length, Caret());
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        var selectedValue = await ExecuteAsync(runspace.Session, Text()![..Text()!.IndexOf(" |", StringComparison.Ordinal)], token);
        Assert.Equal(17, Assert.IsType<int>(Assert.Single(selectedValue.OutputObjects)));

        string? Text() => commandBar ? command.Text : editor.Text;
        int Caret() => commandBar ? command.CaretIndex : editor.CaretOffset;
    }

    [AvaloniaFact]
    public async Task QuotedPrefixReplacesOnlyTheIndexLiteral()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var session = Assert.Single(shell.ViewModel.Runspaces).Session;
        var token = TestContext.Current.CancellationToken;
        await SeedAsync(session, token);
        const string head = "Write-Output $stationMap[\"O";
        const string suffix = "\"] # keep";
        var start = head.IndexOf('"');
        foreach (var items in new[]
        {
            await session.CompleteAsync(head + suffix, head.Length, token),
            await session.CompleteEditorAsync(head + suffix, head.Length, token)
        })
        {
            var row = Assert.Single(items);
            Assert.Equal((Keys[1], start, 3), (row.CompletionText, row.ReplacementIndex, row.ReplacementLength));
        }

        var all = await session.CompleteAsync(Receiver + "[]", Receiver.Length + 1, token);
        foreach (var (key, expected) in new[] { (Keys[2], 23), (Keys[3], 29) })
        {
            var row = Assert.Single(all, item => item.CompletionText == key);
            var actual = await ExecuteAsync(session, (Receiver + "[]").Insert(row.ReplacementIndex, row.CompletionText), token);
            Assert.Equal(expected, Assert.IsType<int>(Assert.Single(actual.OutputObjects)));
        }
    }

    private static Task<ExecutionSummary> SeedAsync(IPowerShellSession session, CancellationToken token) => ExecuteAsync(session, """
        $global:stationMap = [ordered]@{
            'North station' = 11
            "O'Brien" = 17
            "D$([char]0x2019)Arcy" = 23
            '$(1+1)' = 29
            'Region' = 31
        }
        """, token);

    private static async Task<ExecutionSummary> ExecuteAsync(IPowerShellSession session, string text, CancellationToken token)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(text), token);
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is ExecutionCompletedEvent complete)
            {
                Assert.Empty(complete.Summary.Errors);
                Assert.False(complete.Summary.WasStopped);
                return complete.Summary;
            }
        }
        throw new InvalidOperationException("The session did not complete the test command.");
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
    }
}
