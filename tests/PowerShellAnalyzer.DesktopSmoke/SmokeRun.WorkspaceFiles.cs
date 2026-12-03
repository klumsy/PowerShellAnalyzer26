using System.Security.Cryptography;
using System.Text;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyWorkspaceFilesAsync(MainWindow window, MainWindowViewModel model, RunspaceTabViewModel runspace)
    {
        Stage("Open the exact nested file from Explorer");
        var root = Directory.CreateDirectory(Path.Combine(scratch, "Workspace [survey]")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(root, "Field reports")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(scratch, "South handoff")).FullName;
        var neighbor = Path.Combine(other, "Next station.ps1");
        await File.WriteAllTextAsync(neighbor, "42");
        const string name = "Relay [north].ps1";
        var path = Path.Combine(nested, name);
        var encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
        const string baseline = "$Station = 'North Pier'\r\n# Survey threshold\r\n$Alarm = 6\r\n# Survey unit\r\n$Unit = 'dBm'\r\n";
        var draft = baseline.Replace("North Pier", "East Pier", StringComparison.Ordinal).Replace("Alarm = 6", "Alarm = 8", StringComparison.Ordinal);
        var disk = baseline.Replace("Alarm = 6", "Alarm = 9", StringComparison.Ordinal).Replace("dBm", "kWh", StringComparison.Ordinal);
        var merged = draft.Replace("dBm", "kWh", StringComparison.Ordinal);
        await File.WriteAllBytesAsync(path, Encode(baseline));
        model.AutoParse = false;
        await model.OpenFolderAsync(other);
        await model.OpenFolderAsync(root);
        var tree = FindByName<TreeView>(window, "SidebarExplorerTree");
        var parent = model.FileExplorerItems.Single(item => item.FullPath == nested);
        parent.IsExpanded = true;
        await WaitUntilAsync(() => parent.ChildrenLoaded);
        await OpenExplorerFileAsync(path);
        var doc = model.SelectedDocument!;
        var editor = FindByName<TextEditor>(window, "Editor");
        await WaitUntilAsync(() => editor.Text == baseline && editor.Bounds.Height > 0);
        var originalBaseline = doc.DiskBaseline;
        editor.Document.Replace(0, baseline.Length, draft);
        Require(doc.IsDirty && doc.Text == draft, "Editing the Explorer document did not retain its draft.");
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        editor.TextArea.Focus();

        if (OperatingSystem.IsWindows())
        {
            await VerifyConcurrentDiskProbeAndSaveAsync();
            Stage("Reject an NTFS sharing violation without truncating the file");
            using var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Press(editor.TextArea, Key.S, PhysicalKey.S, modifier);
            await WaitUntilAsync(() => model.StatusText.StartsWith($"Could not save {name}:", StringComparison.Ordinal),
                () => model.StatusText);
            Require(doc.IsDirty && doc.Text == draft && ReferenceEquals(doc.DiskBaseline, originalBaseline) &&
                (await File.ReadAllBytesAsync(path)).SequenceEqual(Encode(baseline)), "The sharing violation changed the draft or disk bytes.");
            _report["WindowsSharingGuard"] = true;
        }

        Stage("Refuse to overwrite an external edit and open Compare with Disk");
        await File.WriteAllBytesAsync(path, Encode(disk));
        Press(editor.TextArea, Key.S, PhysicalKey.S, modifier);
        await WaitUntilAsync(() => model.StatusText.StartsWith($"Save conflict: {name}", StringComparison.Ordinal),
            () => model.StatusText);
        Require(editor.TextArea.IsFocused && doc.Text == draft && doc.IsDirty &&
            (await File.ReadAllBytesAsync(path)).SequenceEqual(Encode(disk)), "Save conflict changed focus, draft, or disk bytes.");
        await CaptureAsync(window, "native-save-conflict.png");
        ClickMenu("CompareWithDiskMenuItem");
        var compare = await GetDialogAsync<DocumentDiskComparisonWindow>(window);
        var review = compare.FindControl<Button>("ReviewMergeButton")!;
        await WaitUntilAsync(() => review.IsEffectivelyVisible && review.IsEffectivelyEnabled && review.Bounds.Height > 0);
        Invoke(review);

        Stage("Resolve a conflict, keep disk-only changes, and save exact UTF-16 bytes");
        var merge = await GetDialogAsync<DocumentDiskMergeWindow>(window);
        var state = (DocumentDiskMergeViewModel)merge.DataContext!;
        var apply = merge.FindControl<Button>("ApplyMergeButton")!;
        await WaitUntilAsync(() => state.Conflicts.Count == 1 && state.SelectedConflict is not null);
        Require(!apply.IsEnabled && state.SelectedConflict!.Editor.Contains("$Alarm = 8", StringComparison.Ordinal) &&
            state.SelectedConflict.Disk.Contains("$Alarm = 9", StringComparison.Ordinal), "The merge did not show the two competing values.");
        await CaptureAsync(merge, "native-merge-conflict.png");
        Invoke(FindByName<Button>(merge, "KeepMergeEditorButton"));
        await WaitUntilAsync(() => apply.IsEffectivelyEnabled && state.Preview == merged);
        Invoke(apply);
        await WaitUntilAsync(() => !merge.IsVisible && editor.TextArea.IsFocused && doc.Text == merged && doc.DiskBaseline.Text == disk);
        Require(doc.IsDirty && (await File.ReadAllBytesAsync(path)).SequenceEqual(Encode(disk)), "Applying the merge wrote to disk before Save.");
        Press(editor.TextArea, Key.S, PhysicalKey.S, modifier);
        await WaitUntilAsync(() => !doc.IsDirty && model.StatusText.StartsWith("Saved", StringComparison.Ordinal), () => model.StatusText);
        var saved = await File.ReadAllBytesAsync(path);
        Require(saved.SequenceEqual(Encode(merged)), "Saving the merged file changed the BOM, CRLF, or content.");
        _report["SaveConflict"] = new { PreservedExternalBytes = true, MergeStayedInEditor = true, Encoding = "UTF-16 LE BOM",
            LineEndings = "CRLF", SavedSha256 = Convert.ToHexString(SHA256.HashData(saved)), FocusReturned = true };

        Stage("Switch folders through Open Recent without losing a dirty draft");
        const string note = "# pending handoff\r\n";
        editor.Document.Insert(editor.Document.TextLength, note);
        ClickMenu("RecentWorkspaceMenuItem");
        var recent = await GetDialogAsync<RecentWorkspaceWindow>(window);
        var query = FindByName<TextBox>(recent, "RecentQuery");
        Peer<IValueProvider>(query).SetValue("South handoff");
        await WaitUntilAsync(() => FindByName<ListBox>(recent, "RecentResults").Items.Count == 1);
        Invoke(FindByName<Button>(recent, "OpenRecentButton"));
        await WaitUntilAsync(() => !recent.IsVisible && model.WorkspaceFolderPath == other);
        await OpenExplorerFileAsync(neighbor);
        var shortDocument = model.SelectedDocument!;
        Require(shortDocument.Text == "42", "The encoding probe did not preserve the short file.");
        var shortEditor = FindByName<TextEditor>(window, "Editor");
        await WaitUntilAsync(() => shortEditor.Text == "42");
        shortEditor.Document.Replace(0, 2, "43\r\n");
        shortEditor.TextArea.Focus();
        Press(shortEditor.TextArea, Key.S, PhysicalKey.S, modifier);
        await WaitUntilAsync(() => !shortDocument.IsDirty && model.StatusText.StartsWith("Saved", StringComparison.Ordinal),
            () => model.StatusText);
        Require((await File.ReadAllBytesAsync(neighbor)).SequenceEqual(Encoding.UTF8.GetBytes("43\r\n")),
            "The short-file write did not preserve UTF-8 and CRLF.");
        Require(model.Documents.Contains(doc) && doc.IsDirty && doc.Text == merged + note &&
            (await File.ReadAllBytesAsync(path)).SequenceEqual(saved) && !runspace.TranscriptBlocks.Any(block => block.HasCommandText),
            "Opening a new root or file changed the original draft, saved bytes, or runspace.");
        await CaptureAsync(window, "native-workspace-switch.png");
        _report["WorkspaceSwitch"] = new { RecentFolder = "South handoff", ExplorerFile = "Next station.ps1", DirtyDraftRetained = true,
            ShortFileReadAndSave = true };

        byte[] Encode(string source) => [.. encoding.GetPreamble(), .. encoding.GetBytes(source)];
        void ClickMenu(string item) => window.FindControl<MenuItem>(item)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        TreeViewItem? Row(string file) => tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(control =>
            control.IsEffectivelyVisible && control.DataContext is FileExplorerItemViewModel entry && entry.FullPath == file);
        async Task OpenExplorerFileAsync(string file)
        {
            await WaitUntilAsync(() => Row(file) is { Bounds.Height: > 0 });
            var row = Row(file)!;
            tree.SelectedItem = row.DataContext;
            row.Focus(NavigationMethod.Tab);
            Press(row, Key.Enter, PhysicalKey.Enter);
            await WaitUntilAsync(() => model.SelectedDocument?.SourcePath == file,
                () => $"Explorer did not open {Path.GetFileName(file)}: {model.StatusText}");
        }
    }

    private async Task VerifyConcurrentDiskProbeAndSaveAsync()
    {
        Stage("Verify simultaneous app disk probes and exclusive saves");
        var files = new WorkspaceFileService();
        var path = Path.Combine(scratch, "Concurrent probe.ps1");
        var text = new string('x', 1024 * 1024) + "\r\n";
        await File.WriteAllTextAsync(path, text, Encoding.Unicode);
        const int passes = 8;
        const int probes = 4;
        for (var i = 0; i < passes; i++)
        {
            var reads = Enumerable.Range(0, probes).Select(_ => files.ReadOpenDocumentDiskStateAsync(path, text)).ToArray();
            var next = (i % 2 == 0 ? 'a' : 'b') + text[1..];
            var save = files.WriteExistingTextIfUnchangedAsync(path, text, next);
            var states = await Task.WhenAll(reads);
            Require(await save == WorkspaceFileWriteResult.Saved &&
                states.All(value => value is OpenDocumentDiskState.Matches or OpenDocumentDiskState.Changed) &&
                (await files.ReadDocumentTextAsync(path)).Text == next,
                "An app disk probe interfered with the exclusive conditional save.");
            text = next;
        }
        _report["ConcurrentDiskProbes"] = new { Saves = passes, Probes = passes * probes, VerifiedBytes = true };
    }
}
