using System.Management.Automation.Language;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class CompletionBoundaryUiTests
{
    private const string Suffix = " | Out-String";
    private const string ModuleCommand = "Get-PsaBoundaryTarget -Target";

    [AvaloniaTheory]
    [InlineData("# keep this comment", TokenKind.Comment)]
    [InlineData(" # keep this comment", TokenKind.Comment)]
    [InlineData("<# keep this comment #>", TokenKind.Comment)]
    [InlineData(">outfile", TokenKind.Redirection)]
    [InlineData("2>&1", TokenKind.Redirection)]
    public async Task CompletingAfterACommaKeepsTheFollowingTokenOnBothSurfaces(string suffix, TokenKind kind)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1000;
        shell.Window.Height = 650;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string lead = "Get-Date | Select-Object -Property Day ";
        const string inserted = lead + ",Date";
        var expected = inserted + (suffix.StartsWith(' ') ? "" : " ") + suffix;

        SetEditorDraft(shell, view, lead + suffix, lead.Length);
        RequestCompletion();
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal("Date", view.VisibleCompletionItems[0]);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        AssertBoundary(document.Text, editor.CaretOffset);

        var (command, popup) = GetCommandControls(shell.Window);
        SetCommandDraft(command, lead + suffix, lead.Length);
        RequestCompletion();
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        var choice = runspace.CommandSuggestions[0];
        Assert.Equal("Date", choice.CompletionText);
        Assert.Equal(lead.Length + 1, choice.Item.ReplacementIndex);
        Assert.Equal(0, choice.Item.ReplacementLength);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        AssertBoundary(command.Text, command.CaretIndex);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        if (suffix.StartsWith('#'))
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "completion-preserves-array-comment.png", shell.ContentRoot)));
        }

        void RequestCompletion()
        {
            shell.Window.KeyTextInput(",");
            if (kind == TokenKind.Redirection)
            {
                Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            }
        }

        void AssertBoundary(string? text, int caret)
        {
            Assert.Equal(expected, text);
            Assert.Equal(inserted.Length, caret);
            Parser.ParseInput(text!, out var tokens, out var errors);
            Assert.Empty(errors);
            var marker = Assert.Single(tokens, token => token.Kind == kind);
            Assert.Equal(caret + 1, marker.Extent.StartOffset);
            Assert.Equal(suffix == ">outfile" ? ">" : suffix.TrimStart(), marker.Text);
        }
    }

    [AvaloniaFact]
    public async Task TabReplacesTheFinalQuotedArrayValueOnBothSurfaces()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1000;
        shell.Window.Height = 650;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await NamedArgumentCompletionTests.InstallArrayBoundaryTabExpansionAsync(runspace.Session, TestContext.Current.CancellationToken);
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string editorLead = "Get-PsaArraySpacing -Value Known,";
        SetEditorDraft(shell, view, editorLead + "'Abc'-Name keep", editorLead.Length + 2);
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["Bare", "'quoted'", "2"], view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-completion-array-replacement.png", shell.ContentRoot)));
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(editorLead + "Bare -Name keep", document.Text);
        Assert.Equal(editorLead.Length + 4, editor.CaretOffset);

        var (command, popup) = GetCommandControls(shell.Window);
        const string commandLead = "Get-PsaArraySpacing -Value:Known,";
        SetCommandDraft(command, commandLead + "'Abc'2>&1", commandLead.Length + 2);
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(["Bare", "'quoted'", "2"], runspace.CommandSuggestions.Select(row => row.CompletionText));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "repl-completion-array-replacement.png", shell.ContentRoot)));
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(commandLead + "Bare 2>&1", command.Text);
        Assert.Equal(commandLead.Length + 4, command.CaretIndex);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task ReplacingAQuotedValuePreservesTheFollowingParameterInTheEditorAndCommandBar()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 900;
        shell.Window.Height = 650;
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        await NamedArgumentCompletionTests.InstallAdjacentReplacementCompleterAsync(runspace.Session, TestContext.Current.CancellationToken);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string lead = "Get-PsaSpacing -Value ";
        const string draft = lead + "'Abc'-Name keep";
        const string result = lead + "Bare -Name keep";
        var caret = lead.Length + 2;
        SetEditorDraft(shell, view, draft, caret);
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["Bare", "'quoted'"], view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-completion-adjacent-replacement.png", shell.ContentRoot)));
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(result, document.Text);
        Assert.Equal(lead.Length + 4, editor.CaretOffset);

        var (command, popup) = GetCommandControls(shell.Window);
        SetCommandDraft(command, draft, caret);
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(["Bare", "'quoted'"], runspace.CommandSuggestions.Select(row => row.CompletionText));
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(result, command.Text);
        Assert.Equal(lead.Length + 4, command.CaretIndex);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task ManualCompletionKeepsAnAdjacentNamedParameterOnBothSurfaces()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1000;
        shell.Window.Height = 700;
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        const string prefix = "Get-Command -CommandType ";
        const string suffix = "-Name Get-Item";
        const string draft = prefix + suffix;
        const string result = prefix + "Cmdlet " + suffix;
        var native = await runspace.Session.CompleteAsync(draft, prefix.Length, TestContext.Current.CancellationToken);
        var ordered = native.Select(item => item.CompletionText).ToArray();
        var choice = Array.IndexOf(ordered, "Cmdlet");
        Assert.True(choice >= 0);

        SetEditorDraft(shell, editorView, draft, prefix.Length);
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(ordered, editorView.VisibleCompletionItems);
        Assert.Equal(draft, document.Text);
        MoveToCmdlet();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-completion-adjacent-parameter.png", shell.ContentRoot)));
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(result, document.Text);
        Assert.Equal((prefix + "Cmdlet").Length, editor.CaretOffset);

        var (commandBox, popup) = GetCommandControls(shell.Window);
        SetCommandDraft(commandBox, draft, prefix.Length);
        Press(shell.Window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(native, runspace.CommandSuggestions.Select(item => item.Item));
        MoveToCmdlet();
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(result, commandBox.Text);
        Assert.Equal((prefix + "Cmdlet").Length, commandBox.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        void MoveToCmdlet()
        {
            for (var index = 0; index < choice; index++)
            {
                Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
            }
        }
    }

    [AvaloniaFact]
    public async Task TypingSpaceBeforeAnotherParameterOpensNativeValuesOnBothSurfaces()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        const string prefix = "Get-Command -CommandType";
        const string suffix = " -Name Get-Item | Out-String";
        const string draft = prefix + suffix;
        const string typed = prefix + " " + suffix;
        const string result = prefix + " Cmdlet" + suffix;
        var typedCaret = prefix.Length + 1;
        var native = await runspace.Session.CompleteAsync(typed, typedCaret, TestContext.Current.CancellationToken);
        Assert.All(native, item =>
        {
            Assert.Equal(CompletionKind.ParameterValue, item.Kind);
            Assert.Equal(typedCaret, item.ReplacementIndex);
            Assert.Equal(0, item.ReplacementLength);
        });
        var ordered = native.Select(item => item.CompletionText).ToArray();
        var choice = Array.IndexOf(ordered, "Cmdlet");
        Assert.True(choice >= 0);

        SetEditorDraft(shell, editorView, draft, prefix.Length);
        shell.Window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(ordered, editorView.VisibleCompletionItems);
        Assert.Equal(typed, document.Text);
        MoveToCmdlet();
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-completion-mid-command-parameter.png", shell.ContentRoot)));
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(result, document.Text);
        Assert.Equal(typedCaret + "Cmdlet".Length, editor.CaretOffset);

        var (commandBox, popup) = GetCommandControls(shell.Window);
        SetCommandDraft(commandBox, draft, prefix.Length);
        shell.Window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => popup.IsOpen &&
            runspace.CommandSuggestions.Any(item => item.Item.ReplacementIndex == typedCaret));
        Assert.Equal(ordered, runspace.CommandSuggestions.Select(item => item.CompletionText));
        MoveToCmdlet();
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(result, commandBox.Text);
        Assert.Equal(typedCaret + "Cmdlet".Length, commandBox.CaretIndex);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);

        void MoveToCmdlet()
        {
            for (var index = 0; index < choice; index++)
            {
                Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData("Get-PsaBoundaryMode -Mode")]
    [InlineData("Get-PsaBoundaryMode")]
    public async Task TypingSpaceOpensBareValidateSetValuesOnBothSurfaces(string command)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await ImportFixtureAsync(shell);
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        const string header = "# leave this line alone\n";
        var typedPrefix = command + " ";
        SetEditorDraft(shell, editorView, header + command + Suffix, header.Length + command.Length);

        shell.Window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(["Cold", "Warm"], editorView.VisibleCompletionItems);
        Assert.Equal(header + typedPrefix + Suffix, document.Text);
        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(header + typedPrefix + "Warm" + Suffix, document.Text);
        Assert.Equal((header + typedPrefix + "Warm").Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);

        var (commandBox, popup) = GetCommandControls(shell.Window);
        SetCommandDraft(commandBox, command + Suffix, command.Length);
        shell.Window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(typedPrefix + Suffix, commandBox.Text);
        var suggestions = Assert.Single(shell.ViewModel.Runspaces).CommandSuggestions;
        Assert.Equal(["Cold", "Warm"], suggestions.Select(item => item.CompletionText));
        Assert.All(suggestions, candidate =>
        {
            Assert.Equal(CompletionKind.ParameterValue, candidate.Item.Kind);
            Assert.Equal(typedPrefix.Length, candidate.Item.ReplacementIndex);
            Assert.Equal(0, candidate.Item.ReplacementLength);
        });
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(typedPrefix + "Cold" + Suffix, commandBox.Text);
        Assert.Equal((typedPrefix + "Cold").Length, commandBox.CaretIndex);
        Assert.False(popup.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData("/")]
    [InlineData("\\")]
    public async Task TypingPathSeparatorUsesSdkMidTokenSpanOnBothSurfaces(string separator)
    {
        var temp = Directory.CreateTempSubdirectory("psa-boundary-");
        try
        {
            const string fileName = "Probe file.txt";
            await File.WriteAllTextAsync(Path.Combine(temp.CreateSubdirectory("nested").FullName, fileName), "",
                TestContext.Current.CancellationToken);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            await RunSetupAsync(shell, $"Set-Location -LiteralPath '{EscapeLiteral(temp.FullName)}' -ErrorAction Stop");
            var document = Assert.Single(shell.ViewModel.Documents);
            var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
            const string command = "Get-Item ";
            const string pathHead = "./nested";
            const string pathTail = "Probe";
            const string draft = command + pathHead + pathTail + Suffix;
            var caret = (command + pathHead).Length;
            var typedDraft = draft.Insert(caret, separator);
            SetEditorDraft(shell, editorView, draft, caret);

            shell.Window.KeyTextInput(separator);
            await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
            Assert.Equal(typedDraft, document.Text);
            var insertion = Assert.Single(editorView.VisibleCompletionItems);
            Assert.Contains(fileName, insertion);
            Assert.StartsWith("'", insertion);
            Press(shell.Window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(command + insertion + Suffix, document.Text);
            Assert.Equal(command.Length + insertion.Length, editor.CaretOffset);
            Assert.False(editorView.IsCompletionWindowOpen);

            var (commandBox, popup) = GetCommandControls(shell.Window);
            SetCommandDraft(commandBox, draft, caret);
            shell.Window.KeyTextInput(separator);
            await UiTestHost.WaitForAsync(() => popup.IsOpen);
            Assert.Equal(typedDraft, commandBox.Text);
            var suggestion = Assert.Single(Assert.Single(shell.ViewModel.Runspaces).CommandSuggestions).Item;
            Assert.Equal(CompletionKind.ProviderItem, suggestion.Kind);
            Assert.Equal(fileName, suggestion.ListItemText);
            Assert.Equal(insertion, suggestion.CompletionText);
            Assert.Equal(command.Length, suggestion.ReplacementIndex);
            Assert.Equal(pathHead.Length + separator.Length + pathTail.Length, suggestion.ReplacementLength);
            Press(shell.Window, Key.Tab, PhysicalKey.Tab);
            Assert.Equal(command + insertion + Suffix, commandBox.Text);
            Assert.Equal(command.Length + insertion.Length, commandBox.CaretIndex);
            Assert.False(popup.IsOpen);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData("@", "{", "} | Out-String", "Name", "Expression", true)]
    [InlineData("@", "{", "", "Name", "Expression", false)]
    [InlineData("@{Name='Label' ", ";", "} | Out-String", "Expression", null, false)]
    [InlineData("@{Name='Label'", ";", "", "Expression", null, false)]
    public async Task TypingHashtableKeyBoundaryOpensNativeCalculatedPropertyKeys(
        string before, string typed, string after, string first, string? second, bool capturePopup)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        const string header = "# Keep this line\nGet-ChildItem | Select-Object ";
        var prefix = header + before;
        SetEditorDraft(shell, editorView, prefix + after, prefix.Length);

        shell.Window.KeyTextInput(typed);

        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(second is null ? [first] : new[] { first, second }, editorView.VisibleCompletionItems);
        Assert.Equal(prefix + typed + after, document.Text);
        if (capturePopup)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "calculated-property-key-completion.png", shell.ContentRoot)));
        }

        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(prefix + typed + first + after, document.Text);
        Assert.Equal((prefix + typed + first).Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesDismissesEditorPopupAndDoesNotLeakImportedCompleter()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var imported = Assert.Single(shell.ViewModel.Runspaces);
        await ImportFixtureAsync(shell);
        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        var isolated = Assert.Single(shell.ViewModel.Runspaces, runspace => runspace != imported);
        Assert.Same(isolated, shell.ViewModel.SelectedRunspace);
        await RunSetupAsync(shell, "function Get-PsaBoundaryTarget { param([string]$Target) }");

        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        var (commandBox, popup) = GetCommandControls(shell.Window);
        const string typedPrefix = ModuleCommand + " ";
        const string draft = ModuleCommand + Suffix;
        const string typedDraft = typedPrefix + Suffix;
        string[] ranked = ["ZuluFixture", "AlphaFixture"];

        shell.ViewModel.SelectedRunspace = imported;
        SetEditorDraft(shell, editorView, draft, ModuleCommand.Length);
        shell.Window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(ranked, editorView.VisibleCompletionItems);

        shell.ViewModel.SelectedRunspace = isolated;
        Assert.False(editorView.IsCompletionWindowOpen);
        Assert.Equal(typedDraft, document.Text);
        var cancellationToken = TestContext.Current.CancellationToken;
        var isolatedEditor = await shell.ViewModel.GetEditorCompletionsAsync(typedDraft, typedPrefix.Length, cancellationToken);
        Assert.DoesNotContain(isolatedEditor, item => ranked.Contains(item.CompletionText));
        SetCommandDraft(commandBox, typedDraft, typedPrefix.Length);
        await shell.ViewModel.ForceRefreshCommandSuggestionsAsync(cancellationToken);
        Assert.DoesNotContain(isolated.CommandSuggestions, candidate => ranked.Contains(candidate.CompletionText));

        shell.ViewModel.SelectedRunspace = imported;
        editorView.FocusEditor();
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(ranked, editorView.VisibleCompletionItems);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal(typedPrefix + "ZuluFixture" + Suffix, document.Text);
        Assert.Equal((typedPrefix + "ZuluFixture").Length, editor.CaretOffset);

        var executedCommands = imported.TranscriptBlocks.Count(block => block.HasCommandText);
        SetCommandDraft(commandBox, draft, ModuleCommand.Length);
        shell.Window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(ranked, imported.CommandSuggestions.Select(item => item.CompletionText));
        Press(shell.Window, Key.Down, PhysicalKey.ArrowDown);
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(typedPrefix + "AlphaFixture" + Suffix, commandBox.Text);
        Assert.Equal((typedPrefix + "AlphaFixture").Length, commandBox.CaretIndex);
        Assert.Equal(executedCommands, imported.TranscriptBlocks.Count(block => block.HasCommandText));
        Assert.False(popup.IsOpen);
    }

    [AvaloniaFact]
    public async Task UnrelatedWhitespaceCommentsAndEditingKeysDoNotOpenCompletion()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        foreach (var (before, typed, after) in new[]
        {
            ("    ", " ", ""),
            ("$value =", " ", " 42"),
            ("Get-Item", " ", " ./known"),
            ("Get-Item ./known ", " ", ""),
            ("Write-Output 'two", " ", "words'"),
            ("1 ", "/", " 2"),
            ("# Prose mentions .SYNOPSI", "S", ""),
            ("<# Get-Item ./nested", "/", " #>"),
            ("# Select-Object @", "{", "}"),
            ("Write-Output \"Select-Object @{Name='Label'", ";", "}\""),
            ("", "Get-Item ./", "")
        })
        {
            SetEditorDraft(shell, editorView, before + after, before.Length);
            shell.Window.KeyTextInput(typed);
            await Task.Delay(200, TestContext.Current.CancellationToken);
            Assert.Equal(before + typed + after, document.Text);
            Assert.False(editorView.IsCompletionWindowOpen, $"Opened after typing '{typed}' in '{before}|{after}'.");
        }

        SetEditorDraft(shell, editorView, "# comment", 0);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("\t# comment", document.Text);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Equal("# comment", document.Text);
        Press(shell.Window, Key.Oem2, PhysicalKey.Slash, RawInputModifiers.Control);
        Assert.Equal(" comment", document.Text);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        editor.Select(document.Text.Length, 0);
        editor.CaretOffset = document.Text.Length;
        Press(shell.Window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(" comment", document.Text.TrimEnd());
        Assert.Contains('\n', document.Text);
        Assert.False(editorView.IsCompletionWindowOpen);
    }

    [AvaloniaFact]
    public async Task EditorOutdentsInsteadOfAcceptingAnAutomaticBoundarySuggestionWithShiftTab()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await ImportFixtureAsync(shell);
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        const string command = "Get-PsaBoundaryMode -Mode";
        SetEditorDraft(shell, editorView, "    " + command, command.Length + 4);

        shell.Window.KeyTextInput(" ");
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Press(shell.Window, Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);

        Assert.Equal(command + " ", document.Text);
        Assert.False(editorView.IsCompletionWindowOpen);
    }

    private static Task ImportFixtureAsync(UiShellHandle shell) => RunSetupAsync(shell,
        $"Import-Module '{EscapeLiteral(TestPaths.GetFixturePath("CompletionBoundaryModule", "CompletionBoundaryModule.psm1"))}' -ErrorAction Stop");

    private static async Task RunSetupAsync(UiShellHandle shell, string script)
    {
        var runspace = shell.ViewModel.SelectedRunspace!;
        runspace.CommandText = script;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.TranscriptBlocks.Any(block => block.CommandText == script));
    }

    private static string EscapeLiteral(string text) => text.Replace("'", "''", StringComparison.Ordinal);

    private static void SetEditorDraft(UiShellHandle shell, DocumentEditorView editorView, string draft, int caret)
    {
        var document = shell.ViewModel.SelectedDocument!;
        document.Text = draft;
        document.CaretOffset = caret;
        editorView.FocusEditor();
    }

    private static (TextBox CommandBox, Popup Popup) GetCommandControls(MainWindow window)
    {
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        return (workspace.FindControl<TextBox>("CommandBox")!, workspace.FindControl<Popup>("CommandSuggestionPopup")!);
    }

    private static void SetCommandDraft(TextBox commandBox, string draft, int caret)
    {
        commandBox.Focus();
        commandBox.Text = draft;
        commandBox.CaretIndex = caret;
    }

    private static void Press(Window window, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
        window.KeyPress(key, modifiers, physicalKey, null);
}
