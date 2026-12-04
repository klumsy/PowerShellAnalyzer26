using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceQuickOpenUiTests
{
    [AvaloniaFact]
    public async Task FileAndSymbolQueryBrowsesTheExactDraftAndNavigatesBack()
    {
        using var fixture = new Workspaces();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var origin = vm.SelectedDocument!;
        await vm.OpenDocumentFromPathAsync(fixture.Release, token);
        var draft = vm.SelectedDocument!;
        draft.Text = "# draft\nfunction Get-SurveyPlan { 'plan' }\nfunction Get-SurveyReading { 'reading' }\n";
        vm.SelectedDocument = origin;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        editor.CaretOffset = 4;
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        dialog.KeyTextInput("scripts/release/build.ps1@Get-Survey");
        Assert.Equal(fixture.Release, Assert.Single(model.Matches).FullPath);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        var symbols = dialog.FindControl<ListBox>("QuickOpenSymbols");
        Assert.NotNull(symbols);
        await UiTestHost.WaitForAsync(() => symbols.IsEffectivelyVisible && symbols.ItemCount == 2);
        Assert.Same(origin, vm.SelectedDocument);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "workspace-quick-open-symbols.png", shell.ContentRoot)));

        model.Query = "scripts/release/build.ps1@Get-SurveyR";
        await UiTestHost.WaitForAsync(() => symbols.ItemCount == 1);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        var offset = draft.Text.IndexOf("Get-SurveyReading", StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && editor.TextArea.IsFocused && editor.CaretOffset == offset);
        Assert.Same(draft, vm.SelectedDocument);
        Assert.True(draft.IsDirty);
        Assert.Equal("# release build", await File.ReadAllTextAsync(fixture.Release, token));
        vm.NavigateSourceBackCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(origin, vm.SelectedDocument) && editor.CaretOffset == 4);
    }

    [AvaloniaFact]
    public async Task RejectsChangedSymbolSourceThenPreviewsTheNewDeclarationWithoutLosingEncoding()
    {
        using var fixture = new Workspaces();
        const string before = "function Start-One { 'one' }\r\nfunction Start-Two { 'two' }\r\n";
        var after = before.Replace("Start-Two", "Start-New", StringComparison.Ordinal);
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(fixture.Verify, before, System.Text.Encoding.Unicode, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var origin = vm.SelectedDocument;
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        dialog.KeyTextInput("verify.ps1@Start");
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => model.SymbolMatches.Count == 2);
        KeyInput(dialog, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Start-Two", model.SelectedSymbol?.Name);
        await File.WriteAllTextAsync(fixture.Verify, after, System.Text.Encoding.Unicode, token);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => model.CanOpen && !model.IsPickingSymbol && model.Status.Contains("Source changed", StringComparison.Ordinal));
        Assert.True(dialog.IsVisible);
        Assert.Same(origin, Assert.Single(vm.Documents));

        model.Query = "verify.ps1@Start-New";
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument is { IsPreview: true });
        var preview = vm.SelectedDocument!;
        Assert.Equal(fixture.Verify, preview.SourcePath);
        Assert.Equal("UTF-16 LE", preview.FileEncodingLabel);
        Assert.Equal(after.IndexOf("Start-New", StringComparison.Ordinal), preview.CaretOffset);
        Assert.Equal(after, await File.ReadAllTextAsync(fixture.Verify, token));
    }

    [AvaloniaFact]
    public async Task LiteralAtFilenameWinsAndFolderRevealDoesNotRequireAMatchingSymbol()
    {
        using var fixture = new Workspaces();
        var literal = Path.Combine(Path.GetDirectoryName(fixture.Dev)!, "build@night.ps1");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(literal, "# durable file name\n'Night build'", token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var origin = vm.SelectedDocument;
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        dialog.KeyTextInput("rls bld@NoSuchSymbol");
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedFileExplorerItem?.FullPath == fixture.Release);
        Assert.Same(origin, Assert.Single(vm.Documents));

        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        dialog = await GetDialogAsync(window);
        model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        dialog.KeyTextInput("build@night.ps1");
        Assert.Equal(literal, Assert.Single(model.Matches).FullPath);
        Assert.Equal("Open", model.OpenLabel);
        model.Query = "scripts/dev/build@night.ps1:2";
        Assert.Equal(literal, Assert.Single(model.Matches).FullPath);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument is { CaretLine: 2 } document &&
            document.SourcePath == literal);
    }

    [AvaloniaFact]
    public async Task ChangingTheQueryDuringSymbolParsingCannotOpenEvenIfTheOriginalQueryReturns()
    {
        using var fixture = new Workspaces();
        var parser = new GatedSymbolParser();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceSymbolParser>(parser));
        var (window, vm) = (shell.Window, shell.ViewModel);
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(fixture.Verify, "# gated quick open\nfunction Test-Verification { 1 }", token);
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var origin = vm.SelectedDocument;
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        model.Query = "verify.ps1@Test";
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        try
        {
            await parser.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            model.Query = "verify.ps1@Missing";
            model.Query = "verify.ps1@Test";
            parser.Release.TrySetResult();
            await UiTestHost.WaitForAsync(() => model.CanOpen);
            Assert.True(dialog.IsVisible);
            Assert.False(model.IsPickingSymbol);
            Assert.Same(origin, Assert.Single(vm.Documents));
            KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument?.SourcePath == fixture.Verify);
        }
        finally
        {
            parser.Release.TrySetResult();
        }
    }

    [AvaloniaFact]
    public async Task FileCoordinatesJumpIntoTheExactDraftAndParticipateInSourceHistory()
    {
        using var fixture = new Workspaces();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var origin = vm.SelectedDocument!;
        await vm.OpenDocumentFromPathAsync(fixture.Release, token);
        var draft = vm.SelectedDocument!;
        draft.Text = "# Release checks\r\n$Target = 'North Pier'\nWrite-Output $Target\r\n";
        vm.SelectedDocument = origin;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        editor.CaretOffset = 4;

        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        dialog.KeyTextInput("scripts/release/build.ps1:3:14");
        Assert.Equal(fixture.Release, Assert.Single(model.Matches).FullPath);
        Assert.Contains("Line 3, column 14", model.Status);
        await UiTestHost.CaptureAsync(dialog, "workspace-quick-open-coordinate.png", shell.ContentRoot);
        dialog.FindControl<TextBox>("QuickOpenQuery")!.SelectAll();
        dialog.KeyTextInput($"{fixture.Release}:3:14");
        Assert.Equal(fixture.Release, Assert.Single(model.Matches).FullPath);
        Assert.Contains("exact path match", model.Status);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && editor.TextArea.IsFocused &&
            editor.TextArea.Caret.Line == 3 && editor.TextArea.Caret.Column == 14);
        Assert.Same(draft, vm.SelectedDocument);
        Assert.True(draft.IsDirty);
        Assert.Equal("# release build", await File.ReadAllTextAsync(fixture.Release, token));

        vm.NavigateSourceBackCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(origin, vm.SelectedDocument) && editor.CaretOffset == 4);
        vm.NavigateSourceForwardCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(draft, vm.SelectedDocument) &&
            editor.TextArea.Caret.Line == 3 && editor.TextArea.Caret.Column == 14);

        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        dialog = await GetDialogAsync(window);
        model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        dialog.KeyTextInput("dv bld:2");
        Assert.Equal(fixture.Dev, Assert.Single(model.Matches).FullPath);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => model.CanOpen && model.Status.Contains("no line 2", StringComparison.Ordinal));
        Assert.True(dialog.IsVisible);
        Assert.Same(draft, vm.SelectedDocument);
        Assert.Equal(2, vm.Documents.Count);

        model.Query = "dv bld:1:3";
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument is { IsPreview: true } preview &&
            preview.SourcePath == fixture.Dev && editor.TextArea.Caret is { Line: 1, Column: 3 });
    }

    [AvaloniaFact]
    public async Task LiteralColonFilenameWinsOnUnixAndInvalidCoordinatesCannotOpenAnotherFile()
    {
        using var fixture = new Workspaces();
        var unixName = fixture.Verify + ":2";
        if (!OperatingSystem.IsWindows()) File.WriteAllText(unixName, "# exact colon file");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(fixture.First.FullName, TestContext.Current.CancellationToken);
        var initial = vm.SelectedDocument;
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        foreach (var query in new[] { $"{fixture.Verify}:0", "verify.ps1:1:2147483648" })
        {
            model.Query = query;
            Assert.Empty(model.Matches);
            Assert.Contains("positive whole numbers", model.Status);
            KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
            Assert.True(dialog.IsVisible);
            Assert.Same(initial, vm.SelectedDocument);
        }

        if (OperatingSystem.IsWindows())
        {
            KeyInput(dialog, Key.Escape, PhysicalKey.Escape);
            return;
        }

        model.Query = "verify.ps1:2";
        Assert.Equal(unixName, Assert.Single(model.Matches).FullPath);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument?.SourcePath == unixName);
        Assert.Equal("# exact colon file", vm.SelectedDocument!.Text);
    }

    [AvaloniaFact]
    public async Task AbbreviatedPathsRevealExactRowAndReuseOnePreviewWithoutTouchingDirtyTabs()
    {
        using var fixture = new Workspaces();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 1060;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var dirty = vm.SelectedDocument!;
        dirty.Text = "# Keep this unsaved draft";
        vm.IsFileExplorerVisible = false;
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");

        var reveal = await SearchAsync("rls bld:400:5", fixture.Release);
        await UiTestHost.WaitForAsync(() => reveal.FindControl<Button>("QuickOpenRevealButton")!.Bounds.Width > 0 &&
            reveal.FindControl<Button>("QuickOpenPreviewButton")!.Bounds.Width > 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(reveal, "workspace-quick-open-actions.png", shell.ContentRoot)));
        KeyInput(reveal, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => !reveal.IsVisible && vm.IsFileExplorerVisible &&
            vm.SelectedFileExplorerItem?.FullPath == fixture.Release && tree.GetVisualDescendants().OfType<TreeViewItem>()
                .Any(row => row.IsFocused && ReferenceEquals(row.DataContext, vm.SelectedFileExplorerItem)));
        var scripts = Assert.Single(vm.FileExplorerItems, item => item.Name == "scripts");
        Assert.True(scripts.IsExpanded && scripts.Children.Single(item => item.Name == "release").IsExpanded);
        Assert.False(scripts.Children.Single(item => item.Name == "dev").IsExpanded);
        Assert.Same(dirty, vm.SelectedDocument);
        Assert.Single(vm.Documents);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-quick-open-revealed.png", shell.ContentRoot)));

        var first = await SearchAsync("rls bld", fixture.Release);
        KeyInput(first, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => !first.IsVisible && vm.SelectedDocument is { IsPreview: true } tab && tab.SourcePath == fixture.Release);
        var releasePreview = vm.SelectedDocument!;
        var second = await SearchAsync("dv bld", fixture.Dev);
        Click(second, second.FindControl<Button>("QuickOpenPreviewButton")!);
        await UiTestHost.WaitForAsync(() => !second.IsVisible && vm.SelectedDocument is { IsPreview: true } tab && tab.SourcePath == fixture.Dev);
        var devPreview = vm.SelectedDocument!;
        Assert.DoesNotContain(releasePreview, vm.Documents);
        Assert.Equal(2, vm.Documents.Count);

        var open = await SearchAsync("dv bld", fixture.Dev);
        KeyInput(open, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !open.IsVisible && !devPreview.IsPreview);
        Assert.Same(devPreview, vm.SelectedDocument);
        Assert.Equal("# Keep this unsaved draft", dirty.Text);
        Assert.True(dirty.IsDirty);
        Assert.Equal(fixture.Release, vm.SelectedFileExplorerItem?.FullPath);

        async Task<WorkspaceQuickOpenWindow> SearchAsync(string query, string path)
        {
            KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            var dialog = await GetDialogAsync(window);
            var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
            dialog.KeyTextInput(query);
            await UiTestHost.WaitForAsync(() => model.CanOpen && model.Matches is [var only] && only.FullPath == path);
            return dialog;
        }
    }

    [AvaloniaFact]
    public async Task ChangingTheQueryWhilePreviewReadsCannotPublishEvenAfterReturningToTheSameMatch()
    {
        using var fixture = new Workspaces();
        var service = new GatedRead(fixture.Verify);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(service));
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var initial = vm.SelectedDocument;
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        model.Query = "vfy:1:4";
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
        await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        try
        {
            Assert.False(model.CanOpen);
            model.Query = "vfy:1:7";
            model.Query = "vfy:1:4";
            service.Release.TrySetResult("# stale content");
            await UiTestHost.WaitForAsync(() => model.CanOpen);
            Assert.True(dialog.IsVisible);
            Assert.Same(initial, vm.SelectedDocument);
            Assert.Single(vm.Documents);
            KeyInput(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument?.SourcePath == fixture.Verify);
            Assert.Equal("# verify build", vm.SelectedDocument!.Text);
            Assert.True(vm.SelectedDocument.IsPreview);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            await UiTestHost.WaitForAsync(() => editor.TextArea.Caret is { Line: 1, Column: 4 });
        }
        finally { service.Release.TrySetCanceled(); }
    }

    [AvaloniaFact]
    public async Task QuickOpenRevealsAPathAddedAfterExplorerLoadedWithoutOpeningIt()
    {
        using var fixture = new Workspaces();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var active = vm.SelectedDocument;
        var additions = fixture.First.CreateSubdirectory("Night shift");
        var path = Path.Combine(additions.FullName, "night-readings.ps1");
        await File.WriteAllTextAsync(path, "throw 'never run'", token);
        Assert.DoesNotContain(vm.FileExplorerItems, item => item.Name == additions.Name);

        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        model.Query = "night-readings";
        await UiTestHost.WaitForAsync(() => model.Matches.Any(match => match.FullPath == path) && model.CanOpen);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);

        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedFileExplorerItem?.FullPath == path);
        Assert.True(vm.FileExplorerItems.Single(item => item.Name == additions.Name).IsExpanded);
        Assert.Same(active, vm.SelectedDocument);
        Assert.Single(vm.Documents);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateRevealCannotExpandOrSelectAfterCancellationOrRemoval(bool removed)
    {
        using var fixture = new Workspaces();
        var service = new GatedRead(fixture.Release, Path.GetDirectoryName(fixture.Release));
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(service));
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var scripts = vm.FileExplorerItems.Single(item => item.Name == "scripts");
        var selected = vm.FileExplorerItems.Single(item => item.FullPath == fixture.Verify);
        vm.SelectedFileExplorerItem = selected;
        vm.IsFileExplorerVisible = false;
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        model.Query = "rls bld";
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter, RawInputModifiers.Alt);
        await service.DirectoryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        try
        {
            if (removed) File.Delete(fixture.Release);
            else KeyInput(dialog, Key.Escape, PhysicalKey.Escape);
            service.DirectoryRelease.TrySetResult();
            await UiTestHost.WaitForAsync(() => model.CanOpen && removed == dialog.IsVisible);
            if (removed)
                Assert.Contains("no longer available", model.Status, StringComparison.Ordinal);
            Assert.False(scripts.IsExpanded);
            Assert.False(vm.IsFileExplorerVisible);
            Assert.Same(selected, vm.SelectedFileExplorerItem);
            Assert.Single(vm.Documents);
            if (removed) KeyInput(dialog, Key.Escape, PhysicalKey.Escape);
        }
        finally { service.DirectoryRelease.TrySetCanceled(); }
    }

    [AvaloniaTheory]
    [InlineData(800, false)]
    [InlineData(1440, true)]
    public async Task SearchUsesOneCompactDialogAndOpensTheIntendedDuplicate(int width, bool keyboard)
    {
        using var fixture = new Workspaces();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        window.Width = width;
        var initial = vm.SelectedDocument!;
        var explorer = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerQuickOpenButton");
        var menuItem = window.FindControl<MenuItem>("WorkspaceQuickOpenMenuItem")!;
        Assert.False(explorer.IsEnabled);
        Assert.False(menuItem.IsEnabled);
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        Assert.True(menuItem.IsEnabled);
        var scripts = Assert.Single(vm.FileExplorerItems, item => item.Name == "scripts");
        vm.SelectedFileExplorerItem = scripts;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var command = UiTestHost.FindRequiredDescendant<TextBox>(window, "CommandBox");
        var target = keyboard ? fixture.Release : fixture.Dev;
        if (keyboard)
        {
            await vm.OpenDocumentFromPathAsync(target, token);
            vm.SelectedDocument!.Text = "# unsaved release draft";
            vm.SelectedDocument = initial;
        }

        await UiTestHost.WaitForAsync(() => explorer.IsEnabled && explorer.Bounds.Width >= 20);
        var refresh = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerRefreshButton");
        var explorerTop = explorer.TranslatePoint(default, window)!.Value;
        var refreshTop = refresh.TranslatePoint(default, window)!.Value;
        Assert.Equal(explorerTop.Y, refreshTop.Y);
        Assert.InRange(explorer.Bounds.Height, 20, 30);
        Assert.True(explorerTop.X + explorer.Bounds.Width <= refreshTop.X);
        Assert.True(editor.TextArea.Focus());
        if (keyboard)
        {
            KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        }
        else
        {
            await UiTestHost.CaptureAsync(window, "workspace-quick-open-explorer-800.png", shell.ContentRoot);
            Click(window, explorer);
        }

        var dialog = await GetDialogAsync(window);
        var query = dialog.FindControl<TextBox>("QuickOpenQuery")!;
        var results = dialog.FindControl<ListBox>("QuickOpenResults")!;
        var open = dialog.FindControl<Button>("QuickOpenButton")!;
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        Assert.Equal(width, window.ClientSize.Width);
        Assert.InRange(dialog.ClientSize.Width, 380, 560);
        Assert.InRange(dialog.ClientSize.Height, 260, 360);
        var scopeLabel = dialog.FindControl<TextBlock>("QuickOpenWorkspaceName")!;
        Assert.Equal("automation-workspace", scopeLabel.Text);
        Assert.Equal(model.Root, ToolTip.GetTip(scopeLabel));
        Assert.InRange(query.Bounds.Height, 24, 40);
        Assert.InRange(results.Bounds.Height, 140, 270);
        Assert.InRange(open.Bounds.Height, 22, 36);
        var queryTop = query.TranslatePoint(default, dialog)!.Value;
        var resultsTop = results.TranslatePoint(default, dialog)!.Value;
        var openTop = open.TranslatePoint(default, dialog)!.Value;
        Assert.True(queryTop.Y + query.Bounds.Height <= resultsTop.Y);
        Assert.True(resultsTop.Y + results.Bounds.Height <= openTop.Y);
        Assert.True(openTop.X + open.Bounds.Width < dialog.ClientSize.Width);

        dialog.KeyTextInput("scripts\\release BUILD");
        await UiTestHost.WaitForAsync(() => model.Matches is [{ RelativePath: "scripts/release/build.ps1" }]);
        query.SelectAll();
        dialog.KeyTextInput("build");
        await UiTestHost.WaitForAsync(() => results.ItemCount == 2 && results.SelectedIndex == 0 && open.IsEnabled);
        Assert.Equal(new[] { "scripts/dev/build.ps1", "scripts/release/build.ps1" }, model.Matches.Select(file => file.RelativePath));
        if (keyboard)
        {
            KeyInput(dialog, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, results.SelectedIndex);
            Assert.True(query.IsFocused);
            KeyInput(dialog, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(0, results.SelectedIndex);
            KeyInput(dialog, Key.Down, PhysicalKey.ArrowDown);
        }
        else
        {
            KeyInput(dialog, Key.Down, PhysicalKey.ArrowDown);
            await UiTestHost.WaitForAsync(() => results.ContainerFromIndex(0) is ListBoxItem { Bounds.Height: >= 20 });
            var row = Assert.IsType<ListBoxItem>(results.ContainerFromIndex(0));
            Assert.Equal("scripts/dev/build.ps1", AutomationProperties.GetName(row));
            Click(dialog, row);
            Assert.Equal(0, results.SelectedIndex);
        }

        await UiTestHost.CaptureAsync(dialog, $"workspace-quick-open-{width}.png", shell.ContentRoot);
        if (keyboard)
        {
            KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        }
        else
        {
            Click(dialog, open);
        }

        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument?.SourcePath == target && editor.TextArea.IsFocused);
        Assert.Equal(2, vm.Documents.Count);
        Assert.Equal(keyboard, vm.SelectedDocument!.IsDirty);
        Assert.Equal(keyboard ? "# unsaved release draft" : "# dev build", vm.SelectedDocument.Text);
        Assert.Same(scripts, vm.SelectedFileExplorerItem);
        Assert.False(scripts.IsExpanded);

        KeyInput(window, Key.P, PhysicalKey.P, RawInputModifiers.Control);
        Assert.True(command.IsFocused);
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Meta);
        var cancelled = await GetDialogAsync(window);
        KeyInput(cancelled, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !cancelled.IsVisible && command.IsFocused);

        var fileMenu = window.FindControl<MenuItem>("FileMenu")!;
        Click(window, fileMenu);
        await UiTestHost.WaitForAsync(() => fileMenu.IsSubMenuOpen && menuItem.IsEffectivelyVisible && menuItem.Bounds.Width > 0);
        Click(TopLevel.GetTopLevel(menuItem)!, menuItem);
        var fromMenu = await GetDialogAsync(window);
        KeyInput(fromMenu, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !fromMenu.IsVisible);

        Assert.True(explorer.Focus());
        KeyInput(window, Key.Enter, PhysicalKey.Enter);
        var fromExplorerKey = await GetDialogAsync(window);
        KeyInput(fromExplorerKey, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !fromExplorerKey.IsVisible && explorer.IsFocused);
    }

    [AvaloniaFact]
    public async Task ExplorerCopiedAbsolutePathPastesExactlyAndReusesTheDirtyTab()
    {
        using var fixture = new Workspaces();
        var root = fixture.First.CreateSubdirectory(
            new string('w', Math.Max(1, 170 - fixture.First.FullName.Length)) + " workspace  with spaces");
        const string name = "Build  task.ps1";
        const string baseline = "# on disk";
        const string draft = "# unsaved draft";
        var target = Path.Combine(root.FullName, name);
        var stale = Path.Combine(root.CreateSubdirectory("duplicate").FullName, name);
        File.WriteAllText(target, baseline);
        File.WriteAllText(stale, "# different file with the same name");
        Assert.True(target.Length > 160);

        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        window.Width = 800;
        window.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(root.FullName, token);
        var initial = vm.SelectedDocument;
        await vm.OpenDocumentFromPathAsync(target, token);
        var dirtyTab = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
        dirtyTab.Text = draft;
        vm.SelectedDocument = initial;
        var documentCount = vm.Documents.Count;

        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        var item = Assert.Single(vm.FileExplorerItems, item => item.FullPath == target);
        TreeViewItem? FindRow() => tree.GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(row => ReferenceEquals(row.DataContext, item) && row.IsEffectivelyVisible && row.Bounds.Height > 0);
        await UiTestHost.WaitForAsync(() => FindRow() is not null);
        var row = FindRow()!;
        var label = row.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("explorer-item-name"));
        Click(window, label, MouseButton.Right);
        MenuItem? FindCopy() => row.ContextMenu?.Items.OfType<MenuItem>()
            .FirstOrDefault(option => Equals(option.Header, "Copy Path") && option.Bounds.Width > 0);
        await UiTestHost.WaitForAsync(() => row.ContextMenu?.IsOpen == true && FindCopy() is not null);
        var copy = FindCopy()!;
        Click(TopLevel.GetTopLevel(copy)!, copy);
        await UiTestHost.WaitForAsync(() => row.ContextMenu is null);
        var clipboard = window.Clipboard!;
        Assert.Equal(target, await clipboard.TryGetTextAsync());
        Assert.Same(initial, vm.SelectedDocument);

        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var query = dialog.FindControl<TextBox>("QuickOpenQuery")!;
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        query.Paste();
        await UiTestHost.WaitForAsync(() => query.Text == target && model.CanOpen && model.Matches.Count == 1);
        Assert.Equal(target, Assert.Single(model.Matches).FullPath);
        Assert.Equal(target, model.SelectedFile?.FullPath);
        await UiTestHost.CaptureAsync(dialog, "workspace-quick-open-copied-path.png", shell.ContentRoot);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && ReferenceEquals(vm.SelectedDocument, dirtyTab));
        Assert.True(dirtyTab.IsDirty);
        Assert.Equal(draft, dirtyTab.Text);
        Assert.Equal(baseline, await File.ReadAllTextAsync(target, token));
        Assert.Equal(documentCount, vm.Documents.Count);

        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        dialog = await GetDialogAsync(window);
        query = dialog.FindControl<TextBox>("QuickOpenQuery")!;
        model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        await PasteAsync(fixture.Verify);
        Assert.Empty(model.Matches);
        Assert.False(model.CanOpen);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.True(dialog.IsVisible);

        await PasteAsync("Build" + new string(' ', 155) + "no such file");
        Assert.Empty(model.Matches);
        Assert.False(model.CanOpen);
        Assert.Contains("exceeds 160 characters", model.Status);

        await PasteAsync(stale);
        Assert.Equal(stale, Assert.Single(model.Matches).FullPath);
        File.Delete(stale);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => model.Matches.Count == 0 && model.Status.StartsWith("Could not open", StringComparison.Ordinal));
        Assert.False(model.CanOpen);
        Assert.True(dialog.IsVisible);
        Assert.Same(dirtyTab, vm.SelectedDocument);
        Assert.Equal(documentCount, vm.Documents.Count);
        KeyInput(dialog, Key.Escape, PhysicalKey.Escape);

        async Task PasteAsync(string text)
        {
            await dialog.Clipboard!.SetTextAsync(text);
            query.SelectAll();
            query.Paste();
            await UiTestHost.WaitForAsync(() => query.Text == text && model.Query == text);
        }
    }

    [AvaloniaFact]
    public async Task KeyboardScrollsResultsAndFilteringStillSearchesBeyondTheDisplayLimit()
    {
        using var fixture = new Workspaces();
        for (var index = 0; index < 110; index++)
        {
            File.WriteAllText(Path.Combine(fixture.Second.FullName, $"task-{index:000}.ps1"), "# task");
        }

        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 800;
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(fixture.Second.FullName, TestContext.Current.CancellationToken);
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var query = dialog.FindControl<TextBox>("QuickOpenQuery")!;
        var results = dialog.FindControl<ListBox>("QuickOpenResults")!;
        var status = dialog.FindControl<TextBlock>("QuickOpenStatus")!;
        var open = dialog.FindControl<Button>("QuickOpenButton")!;
        dialog.KeyTextInput("task");
        await UiTestHost.WaitForAsync(() => results.ItemCount == 80 && results.SelectedIndex == 0);
        Assert.Contains("Showing 80 of 110", status.Text);
        var scroll = Assert.Single(results.GetVisualDescendants().OfType<ScrollViewer>());
        for (var index = 0; index < 14; index++)
        {
            KeyInput(dialog, Key.Down, PhysicalKey.ArrowDown);
        }

        Assert.True(query.IsFocused);
        Assert.Equal(14, results.SelectedIndex);
        await UiTestHost.WaitForAsync(() => scroll.Offset.Y > 0 && results.ContainerFromIndex(14) is ListBoxItem row &&
            row.TranslatePoint(default, scroll) is { Y: >= 0 } top && top.Y + row.Bounds.Height <= scroll.Bounds.Height);

        query.SelectAll();
        dialog.KeyTextInput("not-in-workspace");
        await UiTestHost.WaitForAsync(() => !open.IsEnabled && results.ItemCount == 0 && status.Text == "No matching files.");
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.True(dialog.IsVisible);

        query.SelectAll();
        dialog.KeyTextInput("task-109.ps1");
        await UiTestHost.WaitForAsync(() => results.ItemCount == 1 && results.SelectedIndex == 0 && open.IsEnabled);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument?.Title == "task-109.ps1");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateScanCannotPopulateMatchingFilesAfterCloseOrWorkspaceSwitch(bool switchWorkspace)
    {
        using var fixture = new Workspaces();
        var discovery = new GatedDiscovery();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileDiscovery>(discovery));
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var first = await GetDialogAsync(window, loaded: false);
        var firstModel = Assert.IsType<WorkspaceQuickOpenViewModel>(first.DataContext);
        Assert.Empty(firstModel.Matches);
        var scanToken = await discovery.Started.Task.WaitAsync(token);

        try
        {
            if (switchWorkspace)
            {
                await vm.OpenFolderAsync(fixture.Second.FullName, token);
            }
            else
            {
                KeyInput(first, Key.Escape, PhysicalKey.Escape);
            }

            await UiTestHost.WaitForAsync(() => !first.IsVisible && scanToken.IsCancellationRequested);
            KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
            var fresh = await GetDialogAsync(window);
            var freshModel = Assert.IsType<WorkspaceQuickOpenViewModel>(fresh.DataContext);
            discovery.Release.SetResult(new WorkspaceFileSnapshot([new WorkspaceFileMatch(fixture.Dev, "late.ps1")], false, 0));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.Empty(firstModel.Matches);
            Assert.DoesNotContain(freshModel.Matches, match => match.RelativePath == "late.ps1");
            Assert.Contains(freshModel.Matches, match => match.RelativePath == (switchWorkspace ? "inspect.ps1" : "verify.ps1"));
            Assert.Single(vm.Documents);
            KeyInput(fresh, Key.Escape, PhysicalKey.Escape);
        }
        finally
        {
            discovery.Release.TrySetCanceled();
        }
    }

    [AvaloniaFact]
    public async Task WorkspaceChangeCancelsAFileReadEvenWhenTheServiceRepliesLate()
    {
        using var fixture = new Workspaces();
        var fileService = new GatedRead(fixture.Verify);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(fileService));
        var window = shell.Window;
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        await vm.OpenFolderAsync(fixture.First.FullName, token);
        var initial = vm.SelectedDocument;
        KeyInput(window, Key.T, PhysicalKey.T, RawInputModifiers.Control);
        var dialog = await GetDialogAsync(window);
        var model = Assert.IsType<WorkspaceQuickOpenViewModel>(dialog.DataContext);
        dialog.KeyTextInput("verify");
        await UiTestHost.WaitForAsync(() => model.Matches is [{ RelativePath: "verify.ps1" }]);
        KeyInput(dialog, Key.Enter, PhysicalKey.Enter);
        var readToken = await fileService.Started.Task.WaitAsync(token);
        try
        {
            Assert.False(model.CanOpen);
            await vm.OpenFolderAsync(fixture.Second.FullName, token);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && readToken.IsCancellationRequested);
            fileService.Release.SetResult("# late file");
            await UiTestHost.WaitForAsync(() => model.CanOpen);
            Assert.Same(initial, vm.SelectedDocument);
            Assert.Single(vm.Documents);
        }
        finally
        {
            fileService.Release.TrySetCanceled();
        }
    }

    private static async Task<WorkspaceQuickOpenWindow> GetDialogAsync(MainWindow owner, bool loaded = true)
    {
        WorkspaceQuickOpenWindow? dialog = null;
        await UiTestHost.WaitForAsync(() =>
        {
            dialog = owner.OwnedWindows.OfType<WorkspaceQuickOpenWindow>().SingleOrDefault();
            return dialog is { IsVisible: true } && dialog.FindControl<TextBox>("QuickOpenQuery") is { IsFocused: true } &&
                (!loaded || dialog.FindControl<ListBox>("QuickOpenResults")!.ItemCount > 0);
        });
        return dialog!;
    }

    private static void Click(TopLevel root, Control control, MouseButton button = MouseButton.Left)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, button);
        root.MouseUp(point, button);
    }

    private static void KeyInput(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        // Headless key-up pumps pending UI work; the dialog may close before it delivers the event.
        if (window is WorkspaceQuickOpenWindow && key is Key.Enter or Key.Escape) return;
        if (window.IsVisible)
        {
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    private sealed class Workspaces : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-quick-open-");

        public Workspaces()
        {
            First = _root.CreateSubdirectory("automation-workspace");
            Second = _root.CreateSubdirectory("next-workspace");
            Dev = Write(First, "scripts/dev", "build.ps1", "# dev build");
            Release = Write(First, "scripts/release", "build.ps1", "# release build");
            Verify = Write(First, "", "verify.ps1", "# verify build");
            Write(Second, "", "inspect.ps1", "# inspect");
        }

        public DirectoryInfo First { get; }
        public DirectoryInfo Second { get; }
        public string Dev { get; }
        public string Release { get; }
        public string Verify { get; }

        private static string Write(DirectoryInfo root, string folder, string fileName, string text)
        {
            var file = Path.Combine(folder.Length == 0 ? root.FullName : root.CreateSubdirectory(folder).FullName, fileName);
            File.WriteAllText(file, text);
            return file;
        }

        public void Dispose() => _root.Delete(recursive: true);
    }

    private sealed class GatedSymbolParser : IWorkspaceSymbolParser
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<SourceSymbol>? Parse(string source, CancellationToken cancellationToken)
        {
            if (source.Contains("# gated quick open", StringComparison.Ordinal) && Started.TrySetResult())
                Release.Task.WaitAsync(cancellationToken).GetAwaiter().GetResult();
            return new WorkspaceSymbolParser().Parse(source, cancellationToken);
        }
    }

    private sealed class GatedDiscovery : IWorkspaceFileDiscovery
    {
        private readonly WorkspaceFileDiscovery _inner = new();
        public TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<WorkspaceFileSnapshot> Release { get; } = new();

        public Task<WorkspaceFileSnapshot> ScanAsync(string root, CancellationToken cancellationToken,
            Func<string, bool>? includeDirectory = null, Func<string, bool>? includeFile = null,
            Func<string, bool, bool>? includePath = null) =>
            Started.TrySetResult(cancellationToken) ? Release.Task : _inner.ScanAsync(root, cancellationToken, includeDirectory, includeFile, includePath);

        public Task<bool> CanOpenAsync(string root, string path, CancellationToken cancellationToken) =>
            _inner.CanOpenAsync(root, path, cancellationToken);
    }

    private sealed class GatedRead(string target, string? directory = null) : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _inner = new();
        public TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DirectoryStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DirectoryRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            var entries = await _inner.GetEntriesAsync(directoryPath, cancellationToken);
            if (directoryPath == directory && DirectoryStarted.TrySetResult()) await DirectoryRelease.Task;
            return entries;
        }

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default) =>
            filePath == target && Started.TrySetResult(cancellationToken) ? Release.Task : _inner.ReadAllTextAsync(filePath, cancellationToken);

        public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.WriteAllTextAsync(filePath, content, cancellationToken);

        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
            CancellationToken cancellationToken = default) => _inner.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, cancellationToken);

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _inner.CreateNewTextAsync(filePath, content, cancellationToken);
    }
}
