using System.Diagnostics;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyWindowsFolderSearchAsync(MainWindow window, MainWindowViewModel model)
    {
        Stage("Find in a Windows Explorer folder without crossing a junction");
        var scope = Directory.CreateDirectory(Path.Combine(scratch, "Field notes")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(scope, "nested")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(scratch, "External notes", "deep")).FullName;
        var draftPath = Path.Combine(scope, "Current.ps1");
        var diskPath = Path.Combine(nested, "Report.ps1");
        const string diskText = "# frozen reading-043";
        await File.WriteAllTextAsync(draftPath, "# saved");
        await File.WriteAllTextAsync(diskPath, diskText);
        await File.WriteAllTextAsync(Path.Combine(other, "Excluded.ps1"), "# excluded reading-099");
        await File.WriteAllTextAsync(Path.Combine(scratch, "Parent.ps1"), "# excluded reading-091");
        var link = Path.Combine(scope, "Alias");
        await CreateJunctionAsync(link, Path.GetDirectoryName(other)!);
        try
        {
            await model.RefreshFileExplorerCommand.ExecuteAsync(null);
            await model.OpenDocumentFromPathAsync(draftPath);
            var draft = model.SelectedDocument!;
            draft.Text = "# draft reading-042";
            var node = model.FileExplorerItems.Single(item => item.FullPath == scope);
            var row = window.GetVisualDescendants().OfType<TreeViewItem>().Single(item => ReferenceEquals(item.DataContext, node));
            var operation = window.ShowExplorerFolderTextSearchAsync(node, row);
            await WaitUntilAsync(() => window.OwnedWindows.OfType<WorkspaceTextSearchWindow>().Any(dialog => dialog.IsVisible),
                () => $"Windows folder search did not open. Anchor available: {model.CanFindInExplorerFolder}; {model.StatusText}");
            var search = window.OwnedWindows.OfType<WorkspaceTextSearchWindow>().Single();
            var searchModel = (WorkspaceTextSearchViewModel)search.DataContext!;
            Peer<IValueProvider>(FindByName<TextBox>(search, "WorkspaceSearchQuery")).SetValue(@"reading-\d+");
            FindByName<CheckBox>(search, "WorkspaceSearchRegex").IsChecked = true;
            Peer<IInvokeProvider>(FindByName<Button>(search, "WorkspaceSearchButton")).Invoke();
            await WaitUntilAsync(() => searchModel.Matches.Count == 2, () => searchModel.Status);
            Require(searchModel.Matches.Select(match => match.RelativePath).SequenceEqual(["Current.ps1", "nested/Report.ps1"]) &&
                searchModel.Matches[0] is { FromDraft: true, MatchedText: "reading-042" }, "Search included a sibling or did not use the unsaved draft.");
            var matches = FindByName<ListBox>(search, "WorkspaceSearchResults");
            matches.SelectedItem = matches.Items.Cast<WorkspaceTextMatch>().Single(match => match.FullPath == diskPath);
            var previewButton = Peer<IInvokeProvider>(FindByName<Button>(search, "WorkspaceSearchOpenButton"));
            previewButton.Invoke();
            await WaitUntilAsync(() => searchModel.Preview?.Text == diskText, () => searchModel.Status);
            Require(FindByName<TextBox>(search, "WorkspaceSearchPreview").IsReadOnly && ReferenceEquals(model.SelectedDocument, draft) &&
                !model.Documents.Any(document => document.SourcePath == diskPath), "A scoped match opened an editable document.");
            await CaptureAsync(search, "native-windows-find-in-folder.png");

            File.Move(diskPath, Path.Combine(scope, "Parked.ps1"));
            await File.WriteAllTextAsync(diskPath, diskText);
            previewButton.Invoke();
            await WaitUntilAsync(() => searchModel.Status.Contains("That line changed", StringComparison.Ordinal) && !searchModel.HasPreview);
            search.Close();
            await operation;

            var service = PowerShellAnalyzer.App.App.Services!.GetRequiredService<IWorkspaceTextSearch>();
            using var anchor = await service.CaptureFolderSearchRootAsync(scratch, default)
                ?? throw new InvalidOperationException("Could not capture the Windows folder-search root.");
            var linkedDescendant = Path.Combine(link, "deep");
            if (await anchor.ReadSourceAsync(scope, Path.Combine(linkedDescendant, "Excluded.ps1"), default) is not null)
                throw new InvalidOperationException("A scoped read crossed a junction.");
            using var aliasedRoot = await service.CaptureFolderSearchRootAsync(linkedDescendant, default);
            Require(aliasedRoot is null, "An intermediate junction was accepted as a workspace root.");
            _report["WindowsFolderSearch"] = new { Matches = 2, Draft = true, ReadOnly = true, JunctionRejected = true, ReplacementRejected = true };
        }
        finally { Directory.Delete(link); }

        static async Task CreateJunctionAsync(string alias, string target)
        {
            // Operate only on the smoke runner's generated paths, never on a user's selected folder.
            Require(!alias.Contains('%') && !target.Contains('%'), "The temporary directory cannot be quoted for mklink.");
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /v:off /c mklink /j \"{alias}\" \"{target}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
            })!;
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Require(process.ExitCode == 0, await process.StandardError.ReadToEndAsync());
        }
    }
}
