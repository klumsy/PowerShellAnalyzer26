using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaFact]
    public async Task CompareThenMergePreservesBothEditsAndUndoRestoresTheOlderSaveGuard()
    {
        using var files = new Workspace();
        var token = TestContext.Current.CancellationToken;
        const string baseline = "$Station = 'North Pier'\r\n# Survey threshold\n$Alarm = 6\n# Survey mode\n$Mode = 'Test'\n# Reading assignment\n$Unit = 'dBm'\n";
        var draft = baseline.Replace("North Pier", "East Pier", StringComparison.Ordinal).Replace("Alarm = 6", "Alarm = 8", StringComparison.Ordinal)
            .Replace("'Test'", "'Observe'", StringComparison.Ordinal);
        var disk = baseline.Replace("Alarm = 6", "Alarm = 9", StringComparison.Ordinal).Replace("'Test'", "'Deploy'", StringComparison.Ordinal)
            .Replace("'dBm'", "'kWh'", StringComparison.Ordinal);
        var expected = draft.Replace("'Observe'", "'Deploy'", StringComparison.Ordinal).Replace("'dBm'", "'kWh'", StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.Script, baseline, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        var doc = vm.SelectedDocument!;
        var oldBaseline = doc.DiskBaseline;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        editor.Document.Replace(0, baseline.Length, draft);
        Assert.Equal(draft, doc.Text);
        await File.WriteAllTextAsync(files.Script, disk, token);
        KeyPress(window, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => vm.StatusText.Contains("Merge Disk Changes", StringComparison.Ordinal));
        await ClickFileMenuItemAsync(window, "CompareWithDiskMenuItem");
        var compare = await GetComparisonAsync(window);
        var mergeButton = compare.FindControl<Button>("ReviewMergeButton")!;
        await UiTestHost.WaitForAsync(() => mergeButton.IsEffectivelyVisible);
        Click(compare, mergeButton);
        var dialog = await GetMergeAsync(window);
        var model = Assert.IsType<DocumentDiskMergeViewModel>(dialog.DataContext);
        await UiTestHost.WaitForAsync(() => model.Conflicts.Count == 2 && model.SelectedConflict is not null);
        var apply = dialog.FindControl<Button>("ApplyMergeButton")!;
        Assert.False(apply.IsEnabled);
        Assert.Contains("$Alarm = 8", model.SelectedConflict!.Editor);
        Assert.Contains("$Alarm = 9", model.SelectedConflict.Disk);
        Assert.Equal(draft, doc.Text);
        Assert.Equal(disk, await File.ReadAllTextAsync(files.Script, token));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "workspace-merge-conflicts.png", shell.ContentRoot)));

        Click(dialog, dialog.FindControl<Button>("KeepMergeEditorButton")!);
        Assert.False(apply.IsEnabled);
        Click(dialog, dialog.FindControl<Button>("NextMergeConflictButton")!);
        await UiTestHost.WaitForAsync(() => model.SelectedConflict?.Location.StartsWith("2.", StringComparison.Ordinal) == true);
        Click(dialog, dialog.FindControl<Button>("TakeMergeDiskButton")!);
        await UiTestHost.WaitForAsync(() => apply.IsEnabled);
        Assert.Equal(expected, model.Preview);
        dialog.FindControl<TabControl>("MergeTabs")!.SelectedItem = dialog.FindControl<TabItem>("MergePreviewTab");
        var preview = dialog.FindControl<TextBox>("MergePreviewText")!;
        await UiTestHost.WaitForAsync(() => preview.IsEffectivelyVisible && preview.Text == expected);
        Assert.True(preview.IsReadOnly);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "workspace-merged-draft.png", shell.ContentRoot)));

        Click(dialog, apply);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && doc.Text == expected && editor.TextArea.IsFocused);
        var mergeBaseline = doc.DiskBaseline;
        Assert.Equal(disk, mergeBaseline.Text);
        Assert.Equal(disk, await File.ReadAllTextAsync(files.Script, token));
        Assert.True(doc.IsDirty);
        KeyPress(window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => doc.Text == draft && ReferenceEquals(doc.DiskBaseline, oldBaseline));
        KeyPress(window, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => vm.StatusText.Contains("Save conflict", StringComparison.Ordinal));
        Assert.Equal(disk, await File.ReadAllTextAsync(files.Script, token));
        KeyPress(window, Key.Y, PhysicalKey.Y, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => doc.Text == expected && ReferenceEquals(doc.DiskBaseline, mergeBaseline));
        KeyPress(window, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => !doc.IsDirty && vm.StatusText.StartsWith("Saved", StringComparison.Ordinal));
        var savedBaseline = doc.DiskBaseline;
        Assert.Equal(expected, await File.ReadAllTextAsync(files.Script, token));
        KeyPress(window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => doc.Text == draft);
        Assert.Same(savedBaseline, doc.DiskBaseline);
        Assert.True(doc.IsDirty);
    }

    [AvaloniaTheory]
    [InlineData("disk")]
    [InlineData("draft")]
    [InlineData("cancel")]
    public async Task StaleOrCancelledMergeLeavesTheDraftAndSaveBaselineUntouched(string change)
    {
        using var files = new Workspace();
        var token = TestContext.Current.CancellationToken;
        const string baseline = "'North'\n# gap\n'Old unit'\n";
        const string disk = "'North'\n# gap\n'New unit'\n";
        const string draft = "'South'\n# gap\n'Old unit'\n";
        var io = new ControlledFiles();
        await File.WriteAllTextAsync(files.Script, baseline, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services => services.AddSingleton<IWorkspaceFileService>(io));
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        var doc = vm.SelectedDocument!;
        doc.Text = draft;
        var stamp = doc.DiskBaseline;
        await File.WriteAllTextAsync(files.Script, disk, token);
        await ClickFileMenuItemAsync(window, "MergeDiskChangesMenuItem");
        var dialog = await GetMergeAsync(window);
        var apply = dialog.FindControl<Button>("ApplyMergeButton")!;
        await UiTestHost.WaitForAsync(() => apply.IsEnabled);
        var pending = Pending<string?>();
        var readToken = CancellationToken.None;
        if (change == "disk") await File.WriteAllTextAsync(files.Script, disk + "# later", token);
        else io.ReadBounded = (_, _, ct) => { readToken = ct; return pending.Task; };
        Click(dialog, apply);
        if (change != "disk")
        {
            await UiTestHost.WaitForAsync(() => readToken.CanBeCanceled);
            if (change == "draft") doc.Text += "# later";
            else KeyPress(dialog, Key.Escape, PhysicalKey.Escape);
            pending.SetResult(disk);
        }
        if (change == "cancel") await UiTestHost.WaitForAsync(() => readToken.IsCancellationRequested && !dialog.IsVisible && !vm.IsDocumentFileOperationInProgress);
        else
        {
            var status = dialog.FindControl<TextBlock>("MergeSummary")!;
            await UiTestHost.WaitForAsync(() => status.Text?.Contains("Nothing was edited", StringComparison.Ordinal) == true);
            Assert.False(apply.IsEnabled);
            KeyPress(dialog, Key.Escape, PhysicalKey.Escape);
        }
        Assert.Same(stamp, doc.DiskBaseline);
        Assert.Equal(change == "draft" ? draft + "# later" : draft, doc.Text);
        Assert.Equal(change == "disk" ? disk + "# later" : disk, await File.ReadAllTextAsync(files.Script, token));
    }

    [AvaloniaFact]
    public async Task KeepingTheOnlyConflictIsUndoableEvenWhenNoTextChanged()
    {
        using var files = new Workspace();
        var token = TestContext.Current.CancellationToken;
        const string original = "$Threshold = 4\n";
        const string disk = "$Threshold = 5\n";
        const string draft = "$Threshold = 6\n";
        await File.WriteAllTextAsync(files.Script, original, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        var doc = vm.SelectedDocument!;
        doc.Text = draft;
        var stamp = doc.DiskBaseline;
        var revision = doc.TextRevision;
        await File.WriteAllTextAsync(files.Script, disk, token);
        await ClickFileMenuItemAsync(window, "MergeDiskChangesMenuItem");
        var dialog = await GetMergeAsync(window);
        dialog.Width = dialog.MinWidth;
        dialog.Height = 367;
        var model = Assert.IsType<DocumentDiskMergeViewModel>(dialog.DataContext);
        var keep = dialog.FindControl<Button>("KeepMergeEditorButton")!;
        var take = dialog.FindControl<Button>("TakeMergeDiskButton")!;
        await UiTestHost.WaitForAsync(() => model.CanResolve && keep.Bounds.Width > 0 && take.Bounds.Width > 0 && dialog.Bounds.Width == dialog.MinWidth);
        foreach (var control in new[] { keep, take, dialog.FindControl<Button>("ApplyMergeButton")! })
        {
            var location = control.TranslatePoint(default, dialog)!.Value;
            Assert.True(new Rect(dialog.ClientSize).Contains(new Rect(location, control.Bounds.Size)));
        }
        Click(dialog, keep);
        Click(dialog, dialog.FindControl<Button>("ApplyMergeButton")!);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && doc.LastSavedText == disk && editor.TextArea.IsFocused);
        Assert.Equal((draft, revision), (doc.Text, doc.TextRevision));
        KeyPress(window, Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(stamp, doc.DiskBaseline));
        Assert.Equal(draft, doc.Text);
        Assert.Equal(disk, await File.ReadAllTextAsync(files.Script, token));
    }

    private static async Task<DocumentDiskMergeWindow> GetMergeAsync(Window main)
    {
        await UiTestHost.WaitForAsync(() => main.OwnedWindows.OfType<DocumentDiskMergeWindow>().Any(window => window.IsVisible && window.Bounds.Height > 0));
        return Assert.Single(main.OwnedWindows.OfType<DocumentDiskMergeWindow>());
    }
}
