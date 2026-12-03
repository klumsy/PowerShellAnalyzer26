using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class DirtyDocumentUiTests
{
    [AvaloniaFact]
    public async Task EditorShowsFileEncodingAndReviewsAnEncodingOnlyConflictWithoutLosingEdits()
    {
        using var files = new Workspace();
        var token = TestContext.Current.CancellationToken;
        const string baseline = "#region @1 Coastal survey\r\n" +
            "$route = 'Qu\u00e9bec - North Pier'\r\n" +
            "$measurements = @(42, 39, 41)\r\n" +
            "[pscustomobject]@{\r\n    Route = $route\r\n    SignalDb = $measurements[0]\r\n    Status = 'Ready'\r\n}\r\n" +
            "#endregion\r\n";
        await File.WriteAllTextAsync(files.Script, baseline, Encoding.Unicode, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1100;
        window.Height = 760;
        await vm.OpenFolderAsync(files.Root.FullName, token);
        await vm.OpenDocumentFromPathAsync(files.Script, token);
        var doc = vm.SelectedDocument!;
        var status = UiTestHost.FindRequiredDescendant<TextBlock>(window, "EditorFileEncoding");
        await UiTestHost.WaitForAsync(() => status.IsEffectivelyVisible && status.Text == "UTF-16 LE");
        Assert.Equal(baseline, doc.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-script-encoding.png", shell.ContentRoot)));

        var utf8Bom = new UTF8Encoding(true);
        await File.WriteAllTextAsync(files.Script, baseline, utf8Bom, token);
        await vm.CheckOpenDocumentDiskStatesAsync(token);
        Assert.Equal(OpenDocumentDiskState.Changed, doc.DiskState);
        await ClickFileMenuItemAsync(window, "CompareWithDiskMenuItem");
        var compare = await GetComparisonAsync(window);
        var comparison = Assert.IsType<DocumentDiskComparisonViewModel>(compare.DataContext);
        await UiTestHost.WaitForAsync(() => comparison.Summary.Contains("Disk: UTF-8 BOM (was UTF-16 LE)", StringComparison.Ordinal));
        Assert.Empty(comparison.Rows);
        Assert.True(comparison.CanMerge);
        Assert.True(compare.FindControl<Border>("EncodingOnlyNotice")!.IsEffectivelyVisible);
        Assert.False(compare.FindControl<ListBox>("ComparisonRows")!.IsEffectivelyVisible);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(compare, "workspace-encoding-conflict.png", shell.ContentRoot)));
        compare.Close();

        doc.Text = baseline.Replace("Ready", "Reviewed", StringComparison.Ordinal);
        await vm.SaveSelectedDocumentAsync(token);
        Assert.Contains("Save conflict", vm.StatusText);
        Assert.Equal(baseline, await File.ReadAllTextAsync(files.Script, token));
        var draft = doc.Text;

        await ClickFileMenuItemAsync(window, "MergeDiskChangesMenuItem");
        var dialog = await GetMergeAsync(window);
        var merge = Assert.IsType<DocumentDiskMergeViewModel>(dialog.DataContext);
        await UiTestHost.WaitForAsync(() => merge.CanApply && merge.Summary.Contains("disk encoding (UTF-8 BOM)", StringComparison.Ordinal));
        Assert.Equal(draft, merge.Preview);
        Click(dialog, dialog.FindControl<Button>("ApplyMergeButton")!);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && status.Text == "UTF-8 BOM");
        Assert.True(doc.IsDirty);
        await vm.SaveSelectedDocumentAsync(token);
        Assert.False(doc.IsDirty);
        Assert.Equal(Encoded(utf8Bom, draft), await File.ReadAllBytesAsync(files.Script, token));

        var destination = Path.Combine(files.Root.FullName, "copy.ps1");
        await vm.SaveSelectedDocumentAsAsync(destination, token);
        Assert.Equal(destination, doc.SourcePath);
        Assert.Equal(Encoded(utf8Bom, draft), await File.ReadAllBytesAsync(destination, token));
        Assert.Equal("UTF-8 BOM", doc.FileEncodingLabel);
    }

    [AvaloniaFact]
    public async Task RecoveryRetainsTheDraftEncodingButDoesNotRebindToAReencodedOriginal()
    {
        using var files = new Workspace();
        var token = TestContext.Current.CancellationToken;
        var profile = files.Root.CreateSubdirectory("Profile").FullName;
        const string baseline = "'R\u00e9seau'\r\n";
        const string draft = "'R\u00e9seau Nord'\r\n";
        await File.WriteAllTextAsync(files.Script, baseline, Encoding.BigEndianUnicode, token);
        await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile,
            workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled))
        {
            await shell.ViewModel.OpenDocumentFromPathAsync(files.Script, token);
            shell.ViewModel.SelectedDocument!.Text = draft;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            Assert.True(RequestPlatformClose(shell.Window));
            var prompt = await GetDialogAsync(shell.Window);
            Click(prompt, prompt.KeepDraftButton);
            await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
        }

        await File.WriteAllTextAsync(files.Script, baseline, new UTF8Encoding(false), token);
        await using var restored = await UiTestHost.LaunchMainWindowAsync(profile,
            workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
        var vm = restored.ViewModel;
        var doc = Assert.Single(vm.Documents);
        Assert.Null(doc.SourcePath);
        Assert.Equal(files.Script, doc.RecoveredFromPath);
        Assert.Equal(draft, doc.Text);
        Assert.Equal("UTF-16 BE", doc.FileEncodingLabel);
        var copy = Path.Combine(files.Root.FullName, "recovered.ps1");
        await vm.SaveSelectedDocumentAsAsync(copy, token);
        Assert.Equal(Encoded(Encoding.BigEndianUnicode, draft), await File.ReadAllBytesAsync(copy, token));
        Assert.Equal(new UTF8Encoding(false).GetBytes(baseline), await File.ReadAllBytesAsync(files.Script, token));
    }

    private static byte[] Encoded(Encoding encoding, string text) => [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];
}
