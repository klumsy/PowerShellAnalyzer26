using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandPaletteUiTests
{
    [AvaloniaFact]
    public async Task GoToLastEditFromThePaletteUsesTheRecordedBufferNotTheFocusedTab()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        owner.AutoParse = false;
        var edited = owner.SelectedDocument!;
        edited.Text = "# Survey";
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        Assert.True(view.FocusEditor());
        view.FindControl<TextEditor>("Editor")!.CaretOffset = edited.Text.Length;
        window.KeyTextInput(" report");
        await UiTestHost.WaitForAsync(() => edited.Text == "# Survey report");
        owner.NewDocumentCommand.Execute(null);
        var other = owner.SelectedDocument!;
        Assert.NotSame(edited, other);
        var palette = await OpenAsync(window, RawInputModifiers.Control);
        palette.KeyTextInput("last edit");
        Assert.Equal("Go to Last Edit", Assert.IsType<CommandPaletteViewModel>(palette.DataContext).Selected!.Title);
        Press(palette, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && ReferenceEquals(owner.SelectedDocument, edited) &&
            edited.CaretOffset == edited.Text.Length);
        Assert.True(owner.NavigateSourceBackCommand.CanExecute(null));
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaTheory]
    [InlineData(RawInputModifiers.Control)]
    [InlineData(RawInputModifiers.Meta)]
    public async Task KeyboardOpensAndCancelsWithoutChangingTheEditorContext(RawInputModifiers primary)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var owner = shell.ViewModel;
        var document = owner.SelectedDocument!;
        document.Text = "$relay = 'North Pier'";
        var editor = shell.Window.GetVisualDescendants().OfType<DocumentEditorView>().Single(view => view.DataContext == document);
        document.CaretOffset = 5;
        Assert.True(editor.FocusEditor());
        Press(window, Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
        var text = UiTestHost.FindRequiredDescendant<TextEditor>(editor);
        var selection = text.SelectedText;
        var caret = document.CaretOffset;

        var palette = await OpenAsync(window, primary);
        var model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.True(model.HasMatches);
        Assert.DoesNotContain(model.Matches, match => match.Group == "Debug");
        palette.KeyTextInput("results csv");
        Assert.Equal("Export Grouped Results as CSV...", model.Selected!.Title);
        Assert.Contains("unavailable", model.Status, StringComparison.OrdinalIgnoreCase);
        Press(palette, Key.Enter, PhysicalKey.Enter);
        Assert.True(palette.IsVisible);
        Assert.Equal("results csv", model.Query);

        Press(palette, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && editor.IsEditorFocused);
        Assert.Same(document, owner.SelectedDocument);
        Assert.Equal("$relay = 'North Pier'", document.Text);
        Assert.Equal(caret, document.CaretOffset);
        Assert.Equal(selection, text.SelectedText);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task MenuAndKeyboardUseTheExistingActionAndKeepRecentActionsFirst()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var before = shell.ViewModel.Documents.Count;
        var window = shell.Window;
        var menu = window.FindControl<MenuItem>("CommandPaletteMenuItem")!;
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var palette = await GetPaletteAsync(window);
        palette.KeyTextInput("new file");
        var model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Equal("New File", model.Selected!.Title);
        Assert.Contains("N", model.Selected.Shortcut);
        Press(palette, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && shell.ViewModel.Documents.Count == before + 1);

        palette = await OpenAsync(window, RawInputModifiers.Control);
        model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Equal("New File", model.Selected!.Title);
        Press(palette, Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => model.Selected?.Title != "New File");
        Assert.True(palette.FindControl<TextBox>("PaletteQuery")!.IsFocused);
        Press(palette, Key.Escape, PhysicalKey.Escape);
        Assert.Equal(before + 1, shell.ViewModel.Documents.Count);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOpenPaletteCannotRunNewDraftTextOrRetargetAPeerRunspace(bool switchRunspace)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var original = owner.SelectedRunspace!;
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var peer = owner.SelectedRunspace!;
        owner.SelectedRunspace = original;
        original.CommandText = "'original command'";
        peer.CommandText = "'peer command'";
        var palette = await OpenAsync(window, RawInputModifiers.Control);
        palette.KeyTextInput("run command");
        var view = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Equal("Run Command", view.Selected!.Title);
        Assert.True(view.CanRun);
        if (switchRunspace) owner.SelectedRunspace = peer;
        else original.CommandText = "'changed while the palette was open'";

        Press(palette, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && owner.StatusText.Contains("context changed", StringComparison.Ordinal));
        foreach (var runspace in new[] { original, peer })
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task RunCommandExecutesTheUnchangedReplDraftOnce()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        var runspace = owner.SelectedRunspace!;
        const string draft = "'Only from the palette'";
        runspace.CommandText = draft;
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        Assert.True(command.Focus());
        var palette = await OpenAsync(window, RawInputModifiers.Control);
        palette.KeyTextInput("run command");
        Assert.Equal("Run Command", Assert.IsType<CommandPaletteViewModel>(palette.DataContext).Selected!.Title);
        Press(palette, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && !runspace.IsBusy && runspace.LastExecutionScriptText == draft);
        Assert.Equal("Only from the palette", Assert.Single(runspace.ResultRows));
        Assert.Single(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.True(command.IsFocused);
    }

    [AvaloniaFact]
    public async Task OpensTheEstablishedChartReviewFromCapturedResults()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1260;
        window.Height = 810;
        var runspace = owner.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.CommandText = "[pscustomobject]@{Name='North Pier'; Uplink=78; Downlink=96}; " +
            "[pscustomobject]@{Name='High Ridge'; Uplink=53; Downlink=69}";
        await owner.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && owner.CanOpenGroupedResultChart);
        var execution = runspace.LatestExecutionRequestId;
        var palette = await OpenAsync(window, RawInputModifiers.Control);
        palette.KeyTextInput("results");
        var model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Contains(model.Matches, match => match is { Title: "Chart Grouped Results...", Available: true });
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(palette, "command-palette-results.png", shell.ContentRoot)));

        palette.FindControl<TextBox>("PaletteQuery")!.Text = "bubble chart";
        await UiTestHost.WaitForAsync(() => model.Selected is { Title: "Chart Grouped Results...", Available: true });
        var run = palette.FindControl<Button>("RunPaletteAction")!;
        await UiTestHost.WaitForAsync(() => run.IsEffectivelyEnabled && run.Bounds.Width > 0);
        var point = run.TranslatePoint(new Point(run.Bounds.Width / 2, run.Bounds.Height / 2), palette)!.Value;
        palette.MouseDown(point, MouseButton.Left);
        palette.MouseUp(point, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultChartWindow>().Any(dialog => dialog.IsVisible));
        var builder = Assert.Single(window.OwnedWindows.OfType<ResultChartWindow>());
        Assert.Equal("2 matching rows", Assert.IsType<ResultChartDraft>(builder.DataContext).Coverage);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Press(builder, Key.Escape, PhysicalKey.Escape);
    }

    [AvaloniaFact]
    public async Task ScriptHelpInsertsIntoTheActiveDraftAndSelectsTheSynopsis()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1210;
        window.Height = 850;
        var document = owner.SelectedDocument!;
        const string source = "#!/usr/bin/env pwsh\n[CmdletBinding()]\nparam([string]$Station)\n\n" +
            "[pscustomobject]@{ Station = $Station; Status = 'Ready' }";
        document.Text = source;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        Assert.True(view.FocusEditor());

        var palette = await OpenAsync(window, RawInputModifiers.Control);
        palette.KeyTextInput("insert script help");
        var model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Equal("Insert Script Help", model.Selected!.Title);
        Assert.True(model.CanRun);
        Press(palette, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !palette.IsVisible && editor.SelectedText == "Describe what this script does.");
        Assert.StartsWith("#!/usr/bin/env pwsh\n\n<#", document.Text);
        Assert.Contains(".PARAMETER Station", document.Text);
        Assert.True(view.IsEditorFocused);
        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "script-help-scaffold.png", shell.ContentRoot)));

        Press(window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        Assert.Equal(source, document.Text);
        var menu = window.FindControl<MenuItem>("InsertScriptHelpMenuItem")!;
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => editor.SelectedText == "Describe what this script does.");
        const string synopsis = "Reports the status of a survey station.";
        window.KeyTextInput(synopsis);
        Assert.Contains(synopsis, document.Text);
        Assert.DoesNotContain("Describe what this script does.", document.Text);

        var file = Path.Combine(files.Root, "Survey station.ps1");
        await owner.SaveSelectedDocumentAsAsync(file, TestContext.Current.CancellationToken);
        Assert.False(document.IsDirty);
        await owner.LoadHelpForQueryAsync(file);
        var runspace = owner.SelectedRunspace!;
        Assert.Equal(RunspaceWorkspaceTab.Help, runspace.SelectedWorkspaceTab);
        var heading = UiTestHost.FindRequiredDescendant<TextBlock>(window, "HelpArticleTitle");
        Assert.Equal("Survey station.ps1", heading.Text);
        Assert.Equal(file, ToolTip.GetTip(heading));
        Assert.Equal(synopsis, runspace.HelpContent?.Synopsis.Trim());
        Assert.Contains(runspace.HelpContent!.Parameters, parameter =>
            parameter.Name == "Station" && parameter.DescriptionParagraphs.Contains("Describe Station."));
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "script-help-saved-article.png", shell.ContentRoot)));

        await owner.SaveSelectedDocumentAsAsync(Path.Combine(files.Root, "notes.txt"), TestContext.Current.CancellationToken);
        Assert.False(menu.IsEffectivelyEnabled);
        palette = await OpenAsync(window, RawInputModifiers.Control);
        palette.KeyTextInput("insert script help");
        model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Equal("Insert Script Help", model.Selected!.Title);
        Assert.False(model.CanRun);
        Press(palette, Key.Escape, PhysicalKey.Escape);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenameSymbolUsesTheCapturedEditorCaret(bool movedCaret)
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        var token = TestContext.Current.CancellationToken;
        var source = await files.WriteAsync("Survey.ps1", "function Get-PsaReading {}\nfunction Get-PsaOther {}\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        await owner.OpenFolderAsync(files.Root, token);
        await owner.OpenDocumentFromPathAsync(source.Path!, token);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = source.Text.IndexOf("Get-PsaReading", StringComparison.Ordinal) + 2;

        var palette = await OpenAsync(window, RawInputModifiers.Control);
        palette.KeyTextInput("rename symbol");
        var model = Assert.IsType<CommandPaletteViewModel>(palette.DataContext);
        Assert.Equal("Rename Symbol...", model.Selected?.Title);
        Assert.True(model.CanRun);
        if (movedCaret) editor.CaretOffset = source.Text.IndexOf("Get-PsaOther", StringComparison.Ordinal) + 2;
        Press(palette, Key.Enter, PhysicalKey.Enter);
        if (movedCaret)
        {
            await UiTestHost.WaitForAsync(() => !model.CanRun);
            Assert.True(palette.IsVisible);
            Assert.Empty(window.OwnedWindows.OfType<WorkspaceReplaceWindow>());
            Press(palette, Key.Escape, PhysicalKey.Escape);
        }
        else
        {
            await UiTestHost.WaitForAsync(() => !palette.IsVisible &&
                window.OwnedWindows.OfType<WorkspaceReplaceWindow>().Any(dialog => dialog.IsVisible));
            var review = Assert.Single(window.OwnedWindows.OfType<WorkspaceReplaceWindow>());
            Assert.Equal("Rename Symbol", review.Title);
            Assert.True(review.FindControl<TextBox>("RenameSymbolInput")!.IsFocused);
            review.Close();
        }
        Assert.Equal(source.Text, owner.SelectedDocument!.Text);
        Assert.False(owner.HasWorkspaceReplacementUndo);
    }

    private static Task<CommandPaletteWindow> OpenAsync(Window window, RawInputModifiers primary)
    {
        Press(window, Key.P, PhysicalKey.P, primary | RawInputModifiers.Shift);
        return GetPaletteAsync(window);
    }

    private static async Task<CommandPaletteWindow> GetPaletteAsync(Window window)
    {
        CommandPaletteWindow? palette = null;
        await UiTestHost.WaitForAsync(() => (palette = window.OwnedWindows.OfType<CommandPaletteWindow>().SingleOrDefault()) is { IsVisible: true } &&
            palette.FindControl<TextBox>("PaletteQuery")!.IsFocused);
        return palette!;
    }

    private static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, physical, null);
    }
}
