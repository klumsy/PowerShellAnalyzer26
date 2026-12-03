using System.Security.Cryptography;
using System.Text;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyExplorerTransferAsync(MainWindow window, MainWindowViewModel vm)
    {
        Stage("Select Explorer files, copy exact paths and move the selection");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var root = Directory.CreateDirectory(Path.Combine(scratch, "Explorer workspace")).FullName;
        var staging = Directory.CreateDirectory(Path.Combine(root, "Staging")).FullName;
        const string scriptName = "01 Relay [input].ps1";
        const string notesName = "02 Notes.ps1";
        const string source = "Write-Output 'relay'\r\n";
        const string notes = "# release notes\r\n";
        var scriptPath = Path.Combine(staging, scriptName);
        var notesPath = Path.Combine(staging, notesName);
        await File.WriteAllTextAsync(scriptPath, source, token);
        await File.WriteAllTextAsync(notesPath, notes, token);
        await vm.OpenFolderAsync(root, token);
        await vm.OpenDocumentFromPathAsync(scriptPath, token);
        var document = vm.SelectedDocument!;
        const string draftComment = "# unsaved calibration";
        document.Text += draftComment;
        document.CaretLine = 1;
        await vm.ToggleBreakpointCommand.ExecuteAsync(null).WaitAsync(token);
        var runspace = vm.SelectedRunspace!;
        await WaitUntilAsync(() => runspace.Breakpoints.Any(entry => entry.Path == scriptPath && entry.Line == 1 && entry.IsBoundEnabled));
        var pointId = runspace.Breakpoints.Single(entry => entry.Path == scriptPath && entry.Line == 1).Id;

        window.SetSidebarPaneWidth(180);
        var tree = FindByName<TreeView>(window, "SidebarExplorerTree");
        var parent = vm.FileExplorerItems.Single(item => item.FullPath == staging);
        parent.IsExpanded = true;
        await WaitUntilAsync(() => parent.ChildrenLoaded && FindRow(scriptPath) is { } first && FindRow(notesPath) is { } next &&
            first.Bounds.Height > 0 && next.Bounds.Height > 0);
        var firstRow = FindRow(scriptPath)!;
        tree.SelectedItem = firstRow.DataContext;
        window.Activate();
        firstRow.Focus(NavigationMethod.Tab);
        await WaitUntilAsync(() => firstRow.IsFocused);
        Press(firstRow, Key.Down, PhysicalKey.ArrowDown, KeyModifiers.Shift);
        var lastRow = FindRow(notesPath)!;
        await WaitUntilAsync(() => tree.SelectedItems.Count == 2 && lastRow.IsFocused);
        var heading = FindByName<TextBlock>(window, "ExplorerHeading");
        await WaitUntilAsync(() => heading.Text == "2 selected");
        var narrow = tree.Bounds.Width;
        window.SetSidebarPaneWidth(300);
        await WaitUntilAsync(() => tree.Bounds.Width > narrow + 100);
        var wide = tree.Bounds.Width;
        window.SetSidebarPaneWidth(180);
        await WaitUntilAsync(() => Math.Abs(tree.Bounds.Width - narrow) < 1 && tree.SelectedItems.Count == 2);

        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var clipboard = window.Clipboard ?? throw new InvalidOperationException("No native clipboard available.");
        Press(lastRow, Key.C, PhysicalKey.C, modifier | KeyModifiers.Shift);
        await WaitUntilAsync(() => vm.StatusText == "Copied 2 Explorer paths.");
        var copied = await clipboard.TryGetTextAsync().WaitAsync(token);
        if (copied != string.Join(Environment.NewLine, scriptPath, notesPath))
            throw new InvalidOperationException("The native clipboard did not preserve exact Explorer paths and order.");

        Press(lastRow, Key.X, PhysicalKey.X, modifier);
        await WaitUntilAsync(() => vm.HasExplorerCut && vm.ExplorerTransferName == "2 items");
        await CaptureAsync(window, "native-explorer-cut-selection.png");
        var movedScript = Path.Combine(root, scriptName);
        var movedNotes = Path.Combine(root, notesName);
        Peer<IInvokeProvider>(FindByName<Button>(window, "ExplorerPasteRoot")).Invoke();
        await WaitUntilAsync(() => !vm.HasExplorerTransfer && File.Exists(movedScript) && File.Exists(movedNotes) &&
            vm.SelectedFileExplorerItem?.FullPath == movedScript && vm.StatusText.StartsWith("Moved 2 items to workspace root.", StringComparison.Ordinal),
            () => $"Explorer did not reveal the moved selection: {vm.StatusText}");
        if (Directory.EnumerateFileSystemEntries(staging).Any() || await File.ReadAllTextAsync(movedScript, token) != source ||
            await File.ReadAllTextAsync(movedNotes, token) != notes || !ReferenceEquals(vm.SelectedDocument, document) ||
            !document.IsDirty || document.SourcePath != movedScript || !document.Text.EndsWith(draftComment, StringComparison.Ordinal) ||
            runspace.Breakpoints.SingleOrDefault(entry => entry.Id == pointId) is not { Line: 1, IsBoundEnabled: true } point ||
            point.Path != movedScript)
            throw new InvalidOperationException($"Explorer did not preserve the dirty document, files or breakpoint {pointId} after moving them.");
        await CaptureAsync(window, "native-explorer-moved-selection.png");
        _report["ExplorerTransfer"] = new
        {
            Rows = new[] { scriptName, notesName }, ClipboardExact = true, DirtyDraftPreserved = true,
            ClipboardSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(copied))),
            BreakpointRebased = true, DiskPayloadUnchanged = true, NarrowTreeWidth = narrow, WideTreeWidth = wide, window.RenderScaling
        };

        TreeViewItem? FindRow(string path) => tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(row =>
            row.IsEffectivelyVisible && row.DataContext is FileExplorerItemViewModel item && item.FullPath == path);
    }
}
