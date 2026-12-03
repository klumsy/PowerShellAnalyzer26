using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyFileClipboardAsync(MainWindow window, MainWindowViewModel model, RunspaceTabViewModel runspace)
    {
        Stage("Paste native external clipboard files into an exact workspace folder");
        var fixtures = Path.Combine(reportDirectory, "Fixtures");
        var workspace = Path.Combine(fixtures, "Workspace");
        var intake = Path.Combine(workspace, "Intake");
        var source = Path.Combine(fixtures, "External");
        const string scriptName = "Relay [north].ps1";
        const string folderName = "Layout pack";
        var script = Path.Combine(intake, scriptName);
        var folder = Path.Combine(intake, folderName);
        if (!Directory.Exists(intake) || !File.Exists(Path.Combine(source, scriptName)))
            throw new InvalidOperationException("Run Test-FileClipboard.ps1 to create the native clipboard fixtures.");
        await model.OpenFolderAsync(workspace);
        var initialDraft = model.SelectedDocument!;
        initialDraft.Text = "# untouched draft";
        var rootItem = model.FileExplorerItems.Single(item => item.FullPath == intake);
        var tree = FindByName<TreeView>(window, "SidebarExplorerTree");
        await WaitUntilAsync(() => Row(intake)?.Bounds.Height > 0);
        tree.SelectedItem = rootItem;
        var intakeRow = Row(intake)!;
        intakeRow.Focus(NavigationMethod.Tab);
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        Press(intakeRow, Key.V, PhysicalKey.V, primary);
        await WaitUntilAsync(() => window.OwnedWindows.OfType<ExplorerClipboardWindow>().Any(dialog =>
            dialog.IsVisible && dialog.TryGetPlatformHandle() is { Handle: var handle } && handle != IntPtr.Zero),
            () => $"The real file clipboard did not open an import review: {model.StatusText}");
        var review = window.OwnedWindows.OfType<ExplorerClipboardWindow>().Single();
        if (review.DataContext is not ExplorerClipboardReview plan || plan.Destination != intake ||
            !plan.Entries.Select(entry => entry.Name).SequenceEqual([scriptName, folderName]) ||
            Directory.EnumerateFileSystemEntries(intake).Any())
            throw new InvalidOperationException("The review did not preserve the live native clipboard paths and exact destination.");
        await CaptureAsync(review, "native-file-clipboard-review.png");
        Peer<IInvokeProvider>(FindByName<Button>(review, "ClipboardImportCopy")).Invoke();
        await WaitUntilAsync(() => !review.IsVisible && File.Exists(script) && Directory.Exists(folder),
            () => $"The clipboard import did not finish: {model.StatusText}");
        var original = File.ReadAllBytes(Path.Combine(source, scriptName));
        if (!File.ReadAllBytes(script).SequenceEqual(original) ||
            !File.ReadAllBytes(Path.Combine(folder, "Settings.psd1")).SequenceEqual(
                File.ReadAllBytes(Path.Combine(source, folderName, "Settings.psd1"))) ||
            !Directory.Exists(Path.Combine(folder, "Empty")) || !ReferenceEquals(model.SelectedDocument, initialDraft))
            throw new InvalidOperationException("Import lost bytes, empty folders, originals or the original editor tab.");

        Stage("Publish selected workspace files for a different process");
        var currentIntake = model.FileExplorerItems.Single(item => item.FullPath == intake);
        currentIntake.IsExpanded = true;
        await WaitUntilAsync(() => currentIntake.ChildrenLoaded && Row(folder)?.Bounds.Height > 0 && Row(script)?.Bounds.Height > 0);
        var folderItem = currentIntake.Children.Single(item => item.FullPath == folder);
        folderItem.IsExpanded = true;
        var settings = Path.Combine(folder, "Settings.psd1");
        await WaitUntilAsync(() => folderItem.ChildrenLoaded && Row(settings)?.Bounds.Height > 0);
        var folderRow = Row(folder)!;
        tree.SelectedItem = folderItem;
        folderRow.Focus(NavigationMethod.Tab);
        tree.SelectedItems.Add(folderItem.Children.Single(item => item.FullPath == settings));
        tree.SelectedItems.Add(currentIntake.Children.Single(item => item.FullPath == script));
        await WaitUntilAsync(() => tree.SelectedItems.Count == 3 && FindByName<TextBlock>(window, "ExplorerHeading").Text == "3 selected");
        Press(folderRow, Key.C, PhysicalKey.C, primary | KeyModifiers.Alt);
        await WaitUntilAsync(() => model.StatusText == "Copied 2 items to the system clipboard.",
            () => $"Native file clipboard publication failed: {model.StatusText}");
        if (model.HasExplorerTransfer || !ReferenceEquals(model.SelectedDocument, initialDraft) ||
            initialDraft.Text != "# untouched draft" || !initialDraft.IsDirty ||
            runspace.TranscriptBlocks.Any(block => block.HasCommandText) || tree.SelectedItems.Count != 3)
            throw new InvalidOperationException("Clipboard publication changed the editor, selection, runspace, or staged transfer.");
        await CaptureAsync(window, "native-file-clipboard-export.png");
        _report["FileClipboard"] = new
        {
            Imported = new[] { scriptName, folderName },
            ExportedPaths = new[] { folder, script },
            SavedBytesUnchanged = true,
            UnsavedDraftUnchanged = true,
            DescendantDeduplicated = true
        };

        TreeViewItem? Row(string path) => tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(row =>
            row.IsEffectivelyVisible && row.DataContext is FileExplorerItemViewModel entry && entry.FullPath == path);
    }
}
