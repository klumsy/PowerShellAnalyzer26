using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView
{
    private const int ExplorerPathGroupLimit = 512;
    private long _explorerSelectionVersion;
    private bool _explorerSelectionUpdatePending;
    private bool _explorerMultipleAtPress;

    private void ConfigureExplorerSelection()
    {
        SidebarExplorerTree.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, SidebarExplorerTree))
                ExplorerSelectionChanged();
        };
        SidebarExplorerTree.AddHandler(TreeViewItem.CollapsedEvent, (_, _) => ExplorerSelectionChanged());
        SidebarExplorerTree.AddHandler(PointerPressedEvent, (_, _) =>
            _explorerMultipleAtPress = SidebarExplorerTree.SelectedItems.Count > 1, RoutingStrategies.Tunnel);
    }

    private void ExplorerSelectionChanged()
    {
        _explorerSelectionVersion++;
        if (DataContext is MainWindowViewModel selectionOwner)
        {
            selectionOwner.CancelExplorerBatchOpen();
            if (SidebarExplorerTree.SelectedItems.Count > 1) selectionOwner.InvalidatePendingExplorerFollow();
        }
        if (_explorerSelectionUpdatePending) return;
        _explorerSelectionUpdatePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var selected = SidebarExplorerTree.SelectedItems;
                if (selected.Count > 1 && SidebarExplorerTree.IsEffectivelyVisible)
                {
                    // Native ranges can cross loading rows; collapsing a branch can
                    // also leave hidden items selected. Neither belongs in a batch.
                    var visible = GetExplorerNavigationRows().Select(row => row.DataContext).ToHashSet(ReferenceEqualityComparer.Instance);
                    foreach (var item in selected.Cast<object>().Where(item => !visible.Contains(item)).ToArray())
                        selected.Remove(item);
                }
                var count = selected.Count;
                ExplorerHeading.Text = count > 1 ? $"{count} selected" : "Explorer";
            }
            finally { _explorerSelectionUpdatePending = false; }
        }, DispatcherPriority.Loaded);
    }

    private async Task<bool> HandleExplorerSelectionKeyAsync(KeyEventArgs e, MainWindowViewModel owner)
    {
        if (e.Handled || _explorerRowMenu?.IsOpen == true ||
            FindRow(e.Source) is not { DataContext: FileExplorerItemViewModel { IsPlaceholder: false } item } row)
            return false;

        var command = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        if (e.Key == Key.C && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Alt) or (KeyModifiers.Meta | KeyModifiers.Alt))
        {
            e.Handled = true;
            if (SidebarExplorerTree.SelectedItems.Count <= 1)
                await CopyExplorerFilesToClipboardAsync(owner, [item]);
            else if (CaptureExplorerSelection(owner) is { } fileSelection)
                await CopyExplorerFilesToClipboardAsync(owner, fileSelection.Items, fileSelection.IsCurrent);
            return true;
        }
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && owner.IsExplorerTransferRunning)
        {
            owner.ClearExplorerTransfer();
            return e.Handled = true;
        }
        if (command && e.Key == Key.A)
        {
            var items = GetExplorerNavigationRows().Select(control => control.DataContext!).ToArray();
            if (items.Length > ExplorerPathGroupLimit)
                owner.StatusText = $"Select up to {ExplorerPathGroupLimit} Explorer items at a time.";
            else
            {
                var selected = SidebarExplorerTree.SelectedItems;
                var visible = items.ToHashSet(ReferenceEqualityComparer.Instance);
                // Keep the existing collection so the native selection anchor survives Select All.
                foreach (var hidden in selected.Cast<object>().Where(existing => !visible.Contains(existing)).ToArray())
                    selected.Remove(hidden);
                var added = items.Except(selected.Cast<object>(), ReferenceEqualityComparer.Instance).ToArray();
                if (selected is AvaloniaList<object> list) list.AddRange(added);
                else foreach (var entry in added) selected.Add(entry);
            }
            return e.Handled = true;
        }
        if (e.KeyModifiers == KeyModifiers.Shift && e.Key is Key.Up or Key.Down)
        {
            var direction = e.Key == Key.Down ? 1 : -1;
            var next = GetExplorerAdjacentRow(row, direction);
            while (next?.DataContext is FileExplorerItemViewModel { IsPlaceholder: true })
                next = GetExplorerAdjacentRow(next, direction);
            if (next is { IsEffectivelyVisible: true } && next.Focus(NavigationMethod.Directional, KeyModifiers.Shift))
                ((Control?)FindExplorerHeader(next) ?? next).BringIntoView();
            return e.Handled = true;
        }
        if (SidebarExplorerTree.SelectedItems.Count <= 1) return false;
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            SidebarExplorerTree.SelectedItem = item;
            return e.Handled = true;
        }
        if (e is { Key: Key.F10, KeyModifiers: KeyModifiers.Shift })
            return e.Handled = OpenExplorerRowMenu(row, item, owner, fromPointer: false);

        if (e.Key == ExplorerTrashGesture.Key && e.KeyModifiers == ExplorerTrashGesture.KeyModifiers)
        {
            e.Handled = true;
            if (owner.CanReviewExplorerTrash(item) && CaptureExplorerSelection(owner) is { } trash &&
                TopLevel.GetTopLevel(this) is MainWindow trashOwner)
                await trashOwner.ShowExplorerTrashAsync(trash.Items, trash.IsCurrent);
            return true;
        }

        var open = e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None };
        var stage = command && e.Key is Key.C or Key.X;
        var copyPath = e.Key == Key.C && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or
            (KeyModifiers.Meta | KeyModifiers.Shift);
        if (open || stage || copyPath)
        {
            e.Handled = true;
            if (CaptureExplorerSelection(owner) is { } selection)
            {
                if (open)
                    await owner.OpenExplorerSelectionAsync(selection.Items, item, selection.IsCurrent);
                else if (stage)
                    owner.StageExplorerTransferSelection(selection.Items, cut: e.Key == Key.X);
                else if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                    await CopyExplorerSelectionPathsAsync(owner, selection, clipboard, relative: false);
            }
            return true;
        }
        if (command && e.Key is Key.V or Key.Enter || e is { Key: Key.F2, KeyModifiers: KeyModifiers.None })
        {
            owner.StatusText = "Select one Explorer item for this action.";
            return e.Handled = true;
        }
        return false;
    }

    private bool OpenExplorerSelectionMenu(TreeViewItem row, FileExplorerItemViewModel item, MainWindowViewModel owner,
        TopLevel topLevel, bool fromPointer)
    {
        if (CaptureExplorerSelection(owner) is not { } selection) return false;
        var menu = CreateExplorerRowMenu(row, fromPointer);
        var fileCount = selection.Items.Count(entry => !entry.IsDirectory);
        var open = new MenuItem
        {
            Header = fileCount == 1 ? "Open Selected File" : $"Open Selected Files ({fileCount})",
            IsEnabled = fileCount is > 0 and <= MainWindowViewModel.ExplorerOpenLimit,
            InputGesture = new KeyGesture(Key.Enter)
        };
        open.Click += async (_, _) =>
        {
            if (IsCurrent())
                await owner.OpenExplorerSelectionAsync(selection.Items, item, selection.IsCurrent);
        };
        var clear = new MenuItem { Header = "Clear Multi-Selection", InputGesture = new KeyGesture(Key.Escape) };
        clear.Click += (_, _) =>
        {
            if (IsCurrent()) SidebarExplorerTree.SelectedItem = item;
        };
        var trash = new MenuItem
        {
            Header = "Move Selected Items to Trash...", InputGesture = ExplorerTrashGesture,
            IsEnabled = owner.CanReviewExplorerTrash(item)
        };
        trash.Click += async (_, _) =>
        {
            if (IsCurrent() && topLevel is MainWindow window)
                await window.ShowExplorerTrashAsync(selection.Items, selection.IsCurrent);
        };
        var copyFiles = CreateExplorerFileClipboardAction("Copy Items to System Clipboard", owner, selection.Items,
            IsCurrent, selection.IsCurrent);
        var actions = new List<Control> { open };
        if (selection.Items.Length == 2 && fileCount == 2 && owner.CanCompareExplorerFiles && topLevel is MainWindow compareOwner &&
            selection.Items.Contains(item))
        {
            var other = selection.Items.Single(entry => !ReferenceEquals(entry, item));
            var compare = new MenuItem { Header = "Compare Selected Files..." };
            ToolTip.SetTip(compare, "Use this row as Current and the other file as Baseline.");
            compare.Click += async (_, _) =>
            {
                if (IsCurrent())
                    await compareOwner.ShowExplorerComparisonAsync(other, item, selection.IsCurrent,
                        () => selection.IsCurrent() && row.IsEffectivelyVisible && row.Focus(NavigationMethod.Tab));
            };
            actions.Add(compare);
        }
        actions.AddRange([StageAction(true), StageAction(false), copyFiles, CopyPathAction(false), CopyPathAction(true), new Separator(), trash, clear]);
        ShowExplorerRowMenu(row, menu, actions);
        return true;

        bool IsCurrent() => ReferenceEquals(_explorerRowMenu, menu) && ReferenceEquals(row.DataContext, item) && selection.IsCurrent();

        MenuItem StageAction(bool cut)
        {
            var action = new MenuItem
            {
                Header = cut ? "Cut Selected Items" : "Copy Selected Items",
                InputGesture = new KeyGesture(cut ? Key.X : Key.C, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)
            };
            action.Click += (_, _) =>
            {
                if (IsCurrent()) owner.StageExplorerTransferSelection(selection.Items, cut);
            };
            return action;
        }

        MenuItem CopyPathAction(bool relative)
        {
            var action = new MenuItem { Header = relative ? "Copy Relative Paths" : "Copy Paths" };
            if (!relative)
                action.InputGesture = new KeyGesture(Key.C, KeyModifiers.Shift |
                    (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control));
            action.Click += async (_, _) =>
            {
                if (IsCurrent() && topLevel.Clipboard is { } clipboard)
                    await CopyExplorerSelectionPathsAsync(owner, selection, clipboard, relative);
            };
            return action;
        }
    }

    private async Task CopyExplorerSelectionPathsAsync(MainWindowViewModel owner, ExplorerSelection selection, IClipboard clipboard,
        bool relative)
    {
        if (!selection.IsCurrent()) return;
        await CopyExplorerPathTextAsync(clipboard, string.Join(Environment.NewLine, relative ? selection.RelativePaths :
            selection.Items.Select(item => item.FullPath)));
        if (selection.IsCurrent()) owner.StatusText = $"Copied {selection.Items.Length} Explorer paths.";
    }

    private async Task CopyExplorerPathTextAsync(IClipboard clipboard, string text)
    {
        (TopLevel.GetTopLevel(this) as MainWindow)?.InvalidateExplorerClipboardExport();
        await clipboard.SetTextAsync(text);
        await clipboard.FlushAsync();
    }

    private MenuItem CreateExplorerFileClipboardAction(string label, MainWindowViewModel owner,
        IReadOnlyList<FileExplorerItemViewModel> items, Func<bool> menuIsCurrent, Func<bool>? selectionIsCurrent = null)
    {
        var action = new MenuItem
        {
            Header = label,
            InputGesture = new KeyGesture(Key.C, KeyModifiers.Alt | (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        };
        ToolTip.SetTip(action, "Paste in your file manager. Unsaved editor changes are not copied.");
        action.Click += async (_, _) =>
        {
            if (menuIsCurrent()) await CopyExplorerFilesToClipboardAsync(owner, items, selectionIsCurrent);
        };
        return action;
    }

    private Task CopyExplorerFilesToClipboardAsync(MainWindowViewModel owner, IReadOnlyList<FileExplorerItemViewModel> items,
        Func<bool>? selectionIsCurrent = null)
    {
        var version = _explorerSelectionVersion;
        return TopLevel.GetTopLevel(this) is MainWindow window &&
            owner.CaptureExplorerClipboardExport(items, () => version == _explorerSelectionVersion &&
                ReferenceEquals(DataContext, owner) && SidebarExplorerTree.IsEffectivelyVisible &&
                selectionIsCurrent?.Invoke() != false) is { } export
            ? window.PublishExplorerFilesAsync(owner, export)
            : Task.CompletedTask;
    }

    private ExplorerSelection? CaptureExplorerSelection(MainWindowViewModel owner)
    {
        if (SidebarExplorerTree.SelectedItems.Count > ExplorerPathGroupLimit)
        {
            owner.StatusText = $"Select up to {ExplorerPathGroupLimit} Explorer items at a time.";
            return null;
        }
        var selected = SidebarExplorerTree.SelectedItems.OfType<FileExplorerItemViewModel>().ToHashSet(ReferenceEqualityComparer.Instance);
        var items = GetExplorerNavigationRows().Select(row => (FileExplorerItemViewModel)row.DataContext!).Where(selected.Contains).ToArray();
        if (items.Length < 2 || items.Length != SidebarExplorerTree.SelectedItems.Count) return null;
        var paths = new List<string>(items.Length);
        var checks = new List<Func<bool>>(items.Length);
        foreach (var item in items)
        {
            if (owner.CaptureExplorerRow(item) is not { } target) return null;
            paths.Add(target.RelativePath);
            checks.Add(target.IsCurrent);
        }
        var version = _explorerSelectionVersion;
        return new(items, paths.ToArray(), () => version == _explorerSelectionVersion && SidebarExplorerTree.IsEffectivelyVisible &&
            ReferenceEquals(DataContext, owner) && checks.All(isCurrent => isCurrent()));
    }

    private Func<Task>? CaptureExplorerPasteForView(MainWindowViewModel owner, FileExplorerItemViewModel? destination)
    {
        var version = _explorerSelectionVersion;
        return owner.CaptureExplorerPaste(destination, () => version == _explorerSelectionVersion && ReferenceEquals(DataContext, owner));
    }

    private Task PasteClipboardForViewAsync(MainWindowViewModel owner, FileExplorerItemViewModel destination)
    {
        var version = _explorerSelectionVersion;
        return TopLevel.GetTopLevel(this) is MainWindow window
            ? window.ShowExplorerClipboardImportAsync(destination, () => version == _explorerSelectionVersion &&
                IsEffectivelyVisible && ReferenceEquals(DataContext, owner))
            : Task.CompletedTask;
    }

    private static ContextMenu CreateExplorerRowMenu(TreeViewItem row, bool fromPointer)
    {
        var menu = new ContextMenu { Placement = fromPointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        if (!fromPointer && FindExplorerHeader(row) is { Bounds.Height: > 0 } header &&
            header.TranslatePoint(default, row) is { } origin)
        {
            // The TreeViewItem bounds include its expanded children.
            menu.PlacementRect = new Rect(origin, header.Bounds.Size);
        }
        return menu;
    }

    private void ShowExplorerRowMenu(TreeViewItem row, ContextMenu menu, IReadOnlyList<Control> actions)
    {
        _explorerRowMenu = menu;
        menu.ItemsSource = actions;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_explorerRowMenu, menu)) _explorerRowMenu = null;
            if (ReferenceEquals(row.ContextMenu, menu)) row.ClearValue(ContextMenuProperty);
        };
        row.ContextMenu = menu;
        menu.Open(row);
    }

    private sealed record ExplorerSelection(FileExplorerItemViewModel[] Items, string[] RelativePaths, Func<bool> IsCurrent);
}
