using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaFact]
    public async Task DiskComparisonReviewsARealSaveConflictWithoutChangingTheFileOrDraft()
    {
        using var files = new Workspace();
        var token = TestContext.Current.CancellationToken;
        const string source = "$Station = 'North relay'\n" +
            "$Samples = @(16.2, 14.5, 17.1)\n" +
            "$Reading = [math]::Round(($Samples | Measure-Object -Average).Average, 1)\n" +
            "$Window = '6 hours'\n" +
            "$Unit = 'kWh'\n" +
            "$Owner = 'Field operations'\n" +
            "[pscustomobject]@{ Station = $Station; Reading = $Reading; Unit = $Unit }\n";
        var disk = source.Replace("North relay", "West relay", StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.Script, source, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root.FullName, token);
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        var document = vm.SelectedDocument!;
        await TypeAsync(shell.Window, document, "# Verify the north meter before publish");
        var draft = document.Text;
        var revision = document.TextRevision;
        var caret = document.CaretOffset;
        await File.WriteAllTextAsync(files.Script, disk, token);
        KeyPress(shell.Window, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => vm.StatusText.Contains("Use File > Compare with Disk", StringComparison.Ordinal));

        await ClickFileMenuItemAsync(shell.Window, "CompareWithDiskMenuItem");
        var dialog = await GetComparisonAsync(shell.Window);
        dialog.Width = 620;
        dialog.Height = 390;
        var model = Assert.IsType<DocumentDiskComparisonViewModel>(dialog.DataContext);
        var list = dialog.FindControl<ListBox>("ComparisonRows")!;
        var next = dialog.FindControl<Button>("NextChangeButton")!;
        var previous = dialog.FindControl<Button>("PreviousChangeButton")!;
        await UiTestHost.WaitForAsync(() => next.IsEffectivelyEnabled && dialog.ClientSize == new Size(620, 390));
        Assert.Equal("+2 editor  /  -1 disk", model.Summary);
        Assert.Equal("$Station = 'West relay'", Assert.IsType<DocumentTextComparison.Line>(list.SelectedItem).Text);
        Assert.False(previous.IsEffectivelyEnabled);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "compare-with-disk-620.png", shell.ContentRoot)));
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        await UiTestHost.WaitForAsync(() => dialog.ClientSize == new Size(460, 280));
        AssertColumnAlignment("ComparisonTextHeading", "ComparisonLineText");
        AssertColumnAlignment("ComparisonEndingHeading", "ComparisonLineEnding");

        Click(dialog, next);
        var selected = Assert.IsType<DocumentTextComparison.Line>(list.SelectedItem);
        Assert.Equal(8, selected.EditorNumber);
        Assert.Equal("EOF", selected.Ending);
        Assert.False(next.IsEffectivelyEnabled);
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);
        KeyPress(dialog, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal("# Verify the north meter before publish", await dialog.Clipboard!.TryGetTextAsync());
        Click(dialog, previous);
        Assert.Equal(1, Assert.IsType<DocumentTextComparison.Line>(list.SelectedItem).DiskNumber);
        KeyPress(dialog, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        await UiTestHost.WaitForAsync(() => editor.IsEditorFocused);
        Assert.Same(document, vm.SelectedDocument);
        Assert.Equal(draft, document.Text);
        Assert.Equal(revision, document.TextRevision);
        Assert.Equal(caret, document.CaretOffset);
        Assert.Equal(source, document.LastSavedText);
        Assert.True(document.IsDirty);
        Assert.Equal(disk, await File.ReadAllTextAsync(files.Script, token));

        void AssertColumnAlignment(string headingName, string rowName)
        {
            var heading = dialog.FindControl<TextBlock>(headingName)!;
            var cell = UiTestHost.FindRequiredDescendant<TextBlock>(list, rowName);
            Assert.Equal(heading.TranslatePoint(default, dialog)!.Value.X, cell.TranslatePoint(default, dialog)!.Value.X, precision: 1);
        }
    }

    [AvaloniaFact]
    public async Task RetiredTabComparisonCancelsTheReadAndCannotReplaceTheNextSnapshot()
    {
        using var files = new Workspace();
        var token = TestContext.Current.CancellationToken;
        var pending = Pending<string?>();
        var io = new ControlledFiles();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IWorkspaceFileService>(io));
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        var saved = vm.SelectedDocument!;
        var untouched = NewDocument(vm);
        var fileMenuItem = shell.Window.FindControl<MenuItem>("CompareWithDiskMenuItem")!;
        Assert.False(fileMenuItem.IsEnabled);
        CancellationToken readToken = default;
        string? requestedPath = null;
        io.ReadBounded = (path, limit, cancellation) =>
        {
            Assert.Equal(DocumentTextComparison.CharacterLimit, limit);
            requestedPath = path;
            readToken = cancellation;
            return pending.Task;
        };
        var header = shell.Window.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Name == "DocumentTabTitle" && ReferenceEquals(text.DataContext, saved));
        var tab = header.FindAncestorOfType<TabItem>()!;
        Click(shell.Window, header, MouseButton.Right);
        await UiTestHost.WaitForAsync(() => tab.ContextMenu is { IsOpen: true } menu &&
            menu.Items.OfType<MenuItem>().Any(item => item.Bounds.Width > 0));
        var compare = tab.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Compare with Disk..."));
        Click(TopLevel.GetTopLevel(compare)!, compare);
        var retired = await GetComparisonAsync(shell.Window);
        var retiredModel = Assert.IsType<DocumentDiskComparisonViewModel>(retired.DataContext);
        await UiTestHost.WaitForAsync(() => readToken.CanBeCanceled);
        Assert.Equal(files.Script, requestedPath);
        Assert.Same(untouched, vm.SelectedDocument);
        KeyPress(retired, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => readToken.IsCancellationRequested);

        io.ReadBounded = null;
        vm.SelectedDocument = saved;
        File.Delete(files.Script);
        await ClickFileMenuItemAsync(shell.Window, "CompareWithDiskMenuItem");
        var current = await GetComparisonAsync(shell.Window);
        var currentModel = Assert.IsType<DocumentDiskComparisonViewModel>(current.DataContext);
        await UiTestHost.WaitForAsync(() => currentModel.Summary.StartsWith("The file is missing", StringComparison.Ordinal));
        pending.SetResult("stale response");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.StartsWith("Reading", retiredModel.Summary);
        Assert.Empty(retiredModel.Rows);
        Assert.Empty(currentModel.Rows);
        Assert.Same(current, Assert.Single(shell.Window.OwnedWindows));
        KeyPress(current, Key.Escape, PhysicalKey.Escape);
    }

    private static async Task<DocumentDiskComparisonWindow> GetComparisonAsync(Window window)
    {
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<DocumentDiskComparisonWindow>()
            .Any(comparison => comparison.IsVisible && comparison.Bounds.Height > 0));
        return Assert.Single(window.OwnedWindows.OfType<DocumentDiskComparisonWindow>());
    }
}
