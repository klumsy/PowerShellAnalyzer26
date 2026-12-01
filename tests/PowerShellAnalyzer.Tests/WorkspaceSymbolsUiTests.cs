using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceSymbolsUiTests
{
    [AvaloniaFact]
    public async Task FindsAndOpensAnUntitledSymbolBeforeOpeningAWorkspaceFolder()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = shell.ViewModel.SelectedDocument!;
        document.Text = "# Scratch\nfunction Test-Standalone {}";
        var window = shell.Window;
        Assert.True(window.FindControl<DocumentAreaView>("DocumentArea")!.FocusActiveEditor());
        Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control | RawInputModifiers.Shift);
        var picker = Assert.Single(window.OwnedWindows.OfType<WorkspaceSymbolsWindow>());
        var model = Assert.IsType<WorkspaceSymbolsViewModel>(picker.DataContext);
        await UiTestHost.WaitForAsync(() => model.CanGoTo);
        Assert.Equal("Open tabs", model.ScopeLabel);
        Assert.Equal("Test-Standalone", Assert.Single(model.VisibleEntries).Symbol.Name);
        Press(picker, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !picker.IsVisible);
        Assert.Equal(document.Text.IndexOf("Test-Standalone", StringComparison.Ordinal), document.CaretOffset);
    }

    [AvaloniaFact]
    public async Task SearchesProjectAndDraftsThenJumpsToExactDuplicateAndNavigatesBack()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-workspace-symbols-");
        try
        {
            var north = Path.Combine(root.CreateSubdirectory("North").FullName, "Relay.ps1");
            var south = Path.Combine(root.CreateSubdirectory("South").FullName, "Relay.ps1");
            var module = Path.Combine(root.CreateSubdirectory("Shared").FullName, "Telemetry.psm1");
            var ignored = Path.Combine(root.CreateSubdirectory("obj").FullName, "Generated.ps1");
            await File.WriteAllTextAsync(north, "function Get-Stale {}\n", token);
            await File.WriteAllTextAsync(south, "# South relay\nfunction Get-Relay { 'south' }", token);
            await File.WriteAllTextAsync(ignored, "function Get-Generated {}", token);
            await File.WriteAllTextAsync(module, "class Telemetry { [string] Format() { return 'ready' } }", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Width = 700;
            window.Height = 575;
            vm.AutoParse = false;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(north, token);
            var draft = vm.SelectedDocument!;
            draft.Text = "#region @1 North relays\nfunction Get-Relay {\n    'north'\n}\n#endregion\nfilter Select-Relay { $_ }";
            await vm.ParseDocumentCommand.ExecuteAsync(null);
            var draftEditor = ActiveEditor(window);
            await UiTestHost.WaitForAsync(() => draftEditor.TextArea.LeftMargins.OfType<FoldingMargin>()
                .Any(margin => margin.FoldingManager.AllFoldings.Count() >= 2));
            var region = draftEditor.TextArea.LeftMargins.OfType<FoldingMargin>().Single().FoldingManager.AllFoldings.First();
            region.IsFolded = true;

            vm.NewDocumentCommand.Execute(null);
            var origin = vm.SelectedDocument!;
            origin.Text = "# Scratch pad\nfunction Test-Scratch {}";
            var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
            ActiveEditor(window).CaretOffset = 5;
            Assert.True(area.FocusActiveEditor());
            Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Meta | RawInputModifiers.Shift);

            var picker = Assert.Single(window.OwnedWindows.OfType<WorkspaceSymbolsWindow>());
            var query = picker.FindControl<TextBox>("SymbolsQuery")!;
            var list = picker.FindControl<ListBox>("SymbolsList")!;
            var model = Assert.IsType<WorkspaceSymbolsViewModel>(picker.DataContext);
            await UiTestHost.WaitForAsync(() => query.IsFocused && model.CanRefresh && list.ItemCount >= 7);
            Assert.Equal(2, model.VisibleEntries.Count(row => row.Symbol.Name == "Get-Relay"));
            Assert.DoesNotContain(model.VisibleEntries, row => row.Symbol.Name is "Get-Stale" or "Get-Generated");
            Assert.Contains(model.VisibleEntries, row => row.Symbol.DisplayName == "Telemetry.Format");
            await UiTestHost.WaitForAsync(() => list.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Name == "SymbolLocation"));
            AssertAligned("SymbolKindHeading", "SymbolKind");
            AssertAligned("SymbolSourceHeading", "SymbolLocation");
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(picker, "workspace-symbols-700.png", shell.ContentRoot)));

            var current = picker.FindControl<ToggleButton>("CurrentFileToggle")!;
            current.IsChecked = true;
            await UiTestHost.WaitForAsync(() => list.ItemCount == 1);
            Assert.Equal("Test-Scratch", Assert.Single(model.VisibleEntries).Symbol.Name);
            current.IsChecked = false;
            Assert.True(query.Focus());
            picker.KeyTextInput("Get-Relay");
            await UiTestHost.WaitForAsync(() => list.ItemCount == 2);
            Assert.Equal(north, model.Selected?.Path);
            Press(picker, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(south, model.Selected?.Path);
            Press(picker, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !picker.IsVisible && vm.SelectedDocument?.SourcePath == south && area.ActiveEditorHasFocus());
            Assert.Equal(vm.SelectedDocument!.Text.IndexOf("Get-Relay", StringComparison.Ordinal), ActiveEditor(window).CaretOffset);
            vm.NavigateSourceBackCommand.Execute(null);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedDocument, origin) && area.ActiveEditorHasFocus());
            Assert.Equal(5, ActiveEditor(window).CaretOffset);

            Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control | RawInputModifiers.Shift);
            picker = Assert.Single(window.OwnedWindows.OfType<WorkspaceSymbolsWindow>());
            model = Assert.IsType<WorkspaceSymbolsViewModel>(picker.DataContext);
            await UiTestHost.WaitForAsync(() => model.CanRefresh && picker.FindControl<TextBox>("SymbolsQuery")!.IsFocused);
            picker.KeyTextInput("Get-Relay North");
            await UiTestHost.WaitForAsync(() => model.CanGoTo && model.VisibleEntries.Count == 1);
            Press(picker, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !picker.IsVisible && ReferenceEquals(vm.SelectedDocument, draft) && area.ActiveEditorHasFocus());
            Assert.Equal(draft.Text.IndexOf("Get-Relay", StringComparison.Ordinal), ActiveEditor(window).CaretOffset);
            Assert.DoesNotContain(ActiveEditor(window).TextArea.LeftMargins.OfType<FoldingMargin>().Single()
                .FoldingManager.AllFoldings, fold => fold.IsFolded);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-symbols-jump-700.png", shell.ContentRoot)));

            void AssertAligned(string headingName, string cellName)
            {
                var heading = picker.FindControl<TextBlock>(headingName)!.TranslatePoint(default, picker)!.Value;
                var cell = list.GetVisualDescendants().OfType<TextBlock>().First(text => text.Name == cellName)
                    .TranslatePoint(default, picker)!.Value;
                Assert.InRange(Math.Abs(cell.X - heading.X), 0, 1);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ChangedDiskOrDraftDoesNotJumpAndRefreshUpdatesTheLocations()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-stale-symbols-");
        try
        {
            var path = Path.Combine(root.FullName, "Sample.ps1");
            await File.WriteAllTextAsync(path, "function Get-Moving {}", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            await vm.OpenFolderAsync(root.FullName, token);
            var origin = vm.SelectedDocument!;
            origin.Text = "function Get-Draft {}";
            var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
            Assert.True(area.FocusActiveEditor());
            window.FindControl<MenuItem>("WorkspaceSymbolsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var picker = Assert.Single(window.OwnedWindows.OfType<WorkspaceSymbolsWindow>());
            var model = Assert.IsType<WorkspaceSymbolsViewModel>(picker.DataContext);
            await UiTestHost.WaitForAsync(() => model.CanGoTo);
            picker.KeyTextInput("Get-Moving");
            await UiTestHost.WaitForAsync(() => model.Selected?.Path == path);
            await File.WriteAllTextAsync(path, "# Inserted line\nfunction Get-Moving {}", token);
            Press(picker, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => model.Feedback.Contains("source changed", StringComparison.Ordinal));
            Assert.True(picker.IsVisible);
            Assert.Same(origin, vm.SelectedDocument);
            Assert.DoesNotContain(vm.Documents, doc => doc.SourcePath == path);
            Assert.False(vm.NavigateSourceBackCommand.CanExecute(null));

            picker.FindControl<Button>("SymbolsRefreshButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => model.CanGoTo && model.Selected?.Symbol.Line == 2);
            model.Query = "Get-Draft";
            await UiTestHost.WaitForAsync(() => model.Selected?.Symbol.Name == "Get-Draft");
            origin.Text = "# Updated draft\nfunction Get-Draft {}";
            Press(picker, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => model.Feedback.Contains("source changed", StringComparison.Ordinal));
            Assert.True(picker.IsVisible);
            Assert.False(vm.NavigateSourceBackCommand.CanExecute(null));
            Press(picker, Key.Escape, PhysicalKey.Escape);
            await UiTestHost.WaitForAsync(() => !picker.IsVisible && area.ActiveEditorHasFocus());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static TextEditor ActiveEditor(Window window) =>
        UiTestHost.FindRequiredDescendant<TextEditor>(window.GetVisualDescendants().OfType<DocumentEditorView>().Single());

    private static void Press(TopLevel owner, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        owner.KeyPress(key, modifiers, physical, null);
        if (owner.IsVisible) owner.KeyRelease(key, modifiers, physical, null);
    }
}
