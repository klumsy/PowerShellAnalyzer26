using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorDraftCompletionUiTests
{
    [AvaloniaFact]
    public async Task NestedRecordCompletionReplacesOnlyTheMemberToken()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1120;
        shell.Window.Height = 800;
        var document = shell.ViewModel.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        const string prefix = "#region @1 Relay Telemetry\n$relay = [pscustomobject]@{\n" +
            "    Station = 'North Ridge'\n" +
            "    Router = [pscustomobject]@{ LatencyMs = 42; 'Last Reading' = 41 }\n" +
            "}\n$relay.Router.";
        const string suffix = " | Out-Null # preserve this\n#endregion";
        document.Text = prefix + "LaTypo" + suffix;
        document.CaretOffset = prefix.Length + 2;
        Assert.True(view.FocusEditor());
        Complete(shell);
        await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("LatencyMs") &&
            shell.Window.GetVisualDescendants().OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(shell.Window);
        Assert.Contains("Source record field", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "nested-record-intellisense.png", shell.ContentRoot)));
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(prefix + "'Last Reading'" + suffix, document.Text);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    private const string Definition = """
        function Get-PsaDraftWidget {
            param([string]$Destination, [string]$Detail)
            throw 'Completion must not run this function'
        }


        """;
    private const string Suffix = " | Out-Null # keep this";

    [AvaloniaFact]
    public async Task CommentMentionDoesNotHideNativeGenericMembersWhenTyping()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var document = shell.ViewModel.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        const string before = "# A function mention is not a declaration\n[System.ValueTuple[int,int]]::new(1,2).";
        document.Text = before + "It" + Suffix;
        document.CaretOffset = before.Length + 2;
        Assert.True(view.FocusEditor());

        shell.Window.KeyTextInput("e");
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(["Item1", "Item2"], view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-native-generic-completion.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(before + "Item2" + Suffix, document.Text);
        Assert.Equal(before.Length + "Item2".Length, document.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
    }

    [AvaloniaTheory]
    [InlineData("$value = Get-PsaDraftWidget\n$value", ".")]
    [InlineData("Get-PsaDraftWidget | Select-Object -Property", " ")]
    public async Task TypingIntoAnEmptyNativeSlotStillShowsInferredProperties(string expression, string typed)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        const string header = "function Get-PsaDraftWidget { [OutputType([System.IO.FileInfo])] param() }\n";
        var draft = header + expression + typed;
        var document = shell.ViewModel.SelectedDocument!;
        document.Text = header + expression;
        document.CaretOffset = document.Text.Length;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(view.FocusEditor());

        var native = await shell.ViewModel.SelectedRunspace!.Session.CompleteAsync(draft, draft.Length,
            TestContext.Current.CancellationToken);
        Assert.Contains(native, item => item.CompletionText == "Extension");
        shell.Window.KeyTextInput(typed);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        var visible = view.VisibleCompletionItems;
        shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.Equal(native.Select(item => item.CompletionText), visible);
        Assert.Equal(draft, document.Text);
    }

    [AvaloniaFact]
    public async Task KeyboardCompletionInsertsTheDraftNameAndParameterWithoutRunningIt()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var document = shell.ViewModel.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);

        document.Text = Definition + "Get-PsaDrTypo" + Suffix;
        document.CaretOffset = (Definition + "Get-PsaDr").Length;
        Assert.True(view.FocusEditor());
        Complete(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["Get-PsaDraftWidget"], view.VisibleCompletionItems);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(Definition + "Get-PsaDraftWidget" + Suffix, document.Text);
        Assert.Equal((Definition + "Get-PsaDraftWidget").Length, editor.CaretOffset);

        const string parameterPrefix = Definition + "Get-PsaDraftWidget -";
        document.Text = parameterPrefix + Suffix;
        document.CaretOffset = parameterPrefix.Length;
        shell.Window.KeyTextInput("D");
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(["-Destination", "-Detail"], view.VisibleCompletionItems);
        Assert.Equal(parameterPrefix + "D" + Suffix, document.Text);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(shell.Window);
        Assert.Contains("draft function", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-draft-completions.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(parameterPrefix + "Detail" + Suffix, document.Text);
        Assert.Equal((parameterPrefix + "Detail").Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task AppliesTheLocalDraftNameAndParameterInsideANestedFunction()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var document = shell.ViewModel.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string header = """
            function Get-PsaScopedWidget { param($RootPath) }

            function Invoke-Outer {
                function Invoke-Inner {
                    function Get-PsaScopedWidget {
                        param([string]$LocalPath)
                        throw 'Do not run this draft'
                    }

            """;
        const string prefix = header + "\n        ";
        const string tail = " | Out-Null\n    }\n}";
        const string command = "Get-PsaScopedWidget";

        document.Text = prefix + "Get-PsaScopedTypo" + tail;
        document.CaretOffset = prefix.Length + "Get-PsaScoped".Length;
        Assert.True(view.FocusEditor());
        Complete(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal([command], view.VisibleCompletionItems);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(prefix + command + tail, document.Text);
        Assert.Equal(prefix.Length + command.Length, editor.CaretOffset);

        const string parameterPrefix = prefix + command + " -";
        document.Text = parameterPrefix + "Typo" + tail;
        document.CaretOffset = parameterPrefix.Length;
        shell.Window.KeyTextInput("L");
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(["-LocalPath"], view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "nested-draft-completion.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(parameterPrefix + "LocalPath" + tail, document.Text);
        Assert.Equal(parameterPrefix.Length + "LocalPath".Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task SwitchingDocumentsOrEditingNeverReusesADraftAndTheCommandBarCannotSeeIt()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var document = owner.SelectedDocument!;
        var runspace = owner.SelectedRunspace!;
        var commandBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        const string query = "Get-PsaDraftWidget -D";
        document.Text = Definition + query;
        document.CaretOffset = document.Text.Length;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(view.FocusEditor());
        Complete(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        runspace.IsBusy = true;
        Assert.False(view.IsCompletionWindowOpen);
        runspace.IsBusy = false;
        Complete(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);

        owner.NewDocumentCommand.Execute(null);
        Assert.False(view.IsCompletionWindowOpen);
        var other = owner.SelectedDocument!;
        other.Text = query;
        other.CaretOffset = query.Length;
        view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(view.FocusEditor());
        Complete(shell);
        await AssertNoSuggestionsAsync();

        owner.SelectedDocument = document;
        view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        Assert.True(view.FocusEditor());
        Complete(shell);
        document.Text = query;
        document.CaretOffset = query.Length;
        await AssertNoSuggestionsAsync();

        document.Text = Definition + query;
        Assert.True(commandBox.Focus());
        commandBox.Text = query;
        commandBox.CaretIndex = query.Length;
        Complete(shell);
        await AssertNoSuggestionsAsync();
        Assert.Equal(query, commandBox.Text);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        async Task AssertNoSuggestionsAsync()
        {
            // Use the same session gate to allow outstanding native completion work to finish.
            await runspace.Session.CompleteAsync(query, query.Length, TestContext.Current.CancellationToken);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            Assert.False(view.IsCompletionWindowOpen);
            Assert.Empty(runspace.CommandSuggestions);
        }
    }

    private static void Complete(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
}
