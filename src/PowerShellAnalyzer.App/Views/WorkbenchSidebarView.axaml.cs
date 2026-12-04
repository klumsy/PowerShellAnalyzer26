using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView : UserControl
{
    private ContextMenu? _explorerRowMenu;

    public event EventHandler<RoutedEventArgs>? OpenFolderRequested;
    public event EventHandler<RoutedEventArgs>? QuickOpenRequested;

    public static IValueConverter PathOrNull { get; } = new FuncValueConverter<string, string?>(GetPathOrNull);

    public static IValueConverter WorkspaceFolderName { get; } = new FuncValueConverter<string, string?>(path =>
        GetPathOrNull(path) is not { } folder ? null :
            Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder);

    public static IValueConverter EmptyTitle { get; } = new FuncValueConverter<string, string>(path =>
        GetPathOrNull(path) is null ? "No folder open" : "This folder is empty");

    public WorkbenchSidebarView()
    {
        InitializeComponent();
        SidebarExplorerTree.AddHandler(KeyDownEvent, OnExplorerKeyDown, RoutingStrategies.Tunnel);
        SidebarExplorerTree.AddHandler(KeyUpEvent, OnExplorerKeyUp, RoutingStrategies.Tunnel);
        KeyboardContextMenu.Attach(SidebarExplorerTree, CaptureExplorerKeyboardMenu);
        ConfigureExplorerSelection();
        ConfigureExplorerTypeNavigation();
        ConfigureExplorerDrag();
        SidebarExplorerTree.ContextRequested += OnExplorerContextRequested;
        DocumentMapList.AddHandler(KeyDownEvent, OnDocumentMapKeyDown, RoutingStrategies.Tunnel);
    }

    private static string? GetPathOrNull(string? path) =>
        string.IsNullOrWhiteSpace(path) || path == "No folder opened." ? null : path;

    private void OnOpenFolderClick(object? sender, RoutedEventArgs e) => OpenFolderRequested?.Invoke(this, e);

    private void OnQuickOpenClick(object? sender, RoutedEventArgs e) => QuickOpenRequested?.Invoke(this, e);

    internal void OpenExplorerViewOptions(MainWindowViewModel owner)
    {
        if (!ReferenceEquals(DataContext, owner) || !ExplorerViewOptionsButton.IsEffectivelyVisible ||
            !ExplorerViewOptionsButton.IsEffectivelyEnabled) return;
        ExplorerViewOptionsButton.Focus(NavigationMethod.Tab);
        ExplorerViewOptionsButton.Flyout?.ShowAt(ExplorerViewOptionsButton);
    }

    private void OnShowAllExplorerItemsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel owner) return;
        var restoreTreeFocus = ReferenceEquals(sender, ExplorerEmptyShowAllButton) && ExplorerEmptyShowAllButton.IsFocused;
        owner.ShowAllExplorerItems();
        if (ReferenceEquals(sender, ExplorerShowAllButton)) ExplorerViewOptionsButton.Flyout?.Hide();
        if (restoreTreeFocus)
            Dispatcher.UIThread.Post(() => FocusExplorer(owner), DispatcherPriority.Loaded);
    }

    private async void OnPasteExplorerRootClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && CaptureExplorerPasteForView(viewModel, null) is { } paste)
            await paste();
    }

    private void OnClearExplorerTransferClick(object? sender, RoutedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.ClearExplorerTransfer();

    private async void OnNewRootScriptClick(object? sender, RoutedEventArgs e) =>
        await ShowRootCreateDialogAsync(isDirectory: false);

    private async void OnNewRootFolderClick(object? sender, RoutedEventArgs e) =>
        await ShowRootCreateDialogAsync(isDirectory: true);

    private async Task ShowRootCreateDialogAsync(bool isDirectory)
    {
        if (DataContext is MainWindowViewModel viewModel && TopLevel.GetTopLevel(this) is Window owner &&
            viewModel.CaptureNewExplorerRootEntry(isDirectory) is { } target)
        {
            await new ExplorerNewScriptWindow(target.Path, target.Create, isDirectory).ShowDialog(owner);
        }
    }

    private void OnCollapseAllFoldersClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.InvalidatePendingExplorerFollow();
        var selected = viewModel.SelectedFileExplorerItem;
        var focused = SidebarExplorerTree.IsKeyboardFocusWithin
            ? FindRow(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement())?.DataContext as FileExplorerItemViewModel
            : null;
        var visibleSelection = selected;
        var visibleFocus = focused;
        var expanded = new List<FileExplorerItemViewModel>();
        var pending = new Stack<(FileExplorerItemViewModel Item, FileExplorerItemViewModel Root)>(
            viewModel.FileExplorerItems.Select(root => (root, root)));
        while (pending.TryPop(out var entry))
        {
            var (item, root) = entry;
            if (ReferenceEquals(item, selected))
            {
                visibleSelection = root;
            }
            if (ReferenceEquals(item, focused))
            {
                visibleFocus = root;
            }
            if (item.IsDirectory && item.IsExpanded)
            {
                expanded.Add(item);
            }

            // Work only with materialized children, including cached branches that are already hidden.
            foreach (var child in item.Children)
            {
                pending.Push((child, root));
            }
        }

        if (visibleFocus is not null && !ReferenceEquals(visibleFocus, focused))
        {
            (SidebarExplorerTree.ContainerFromItem(visibleFocus) ?? SidebarExplorerTree).Focus();
        }
        // Move selection before the old row is hidden so the tree never needs to choose another branch.
        viewModel.SelectedFileExplorerItem = visibleSelection;
        for (var i = expanded.Count - 1; i >= 0; i--)
        {
            expanded[i].IsExpanded = false;
        }

        if (visibleSelection is not null && !ReferenceEquals(visibleSelection, selected))
        {
            BringRevealedFileIntoView(visibleSelection, () => ReferenceEquals(DataContext, viewModel) &&
                ReferenceEquals(viewModel.SelectedFileExplorerItem, visibleSelection));
        }
    }

    private void OnExplorerActionGettingFocus(object? sender, FocusChangingEventArgs e)
    {
        // Toolbar clicks keep the editor as the focus origin; Tab can still focus the buttons.
        if (e.NavigationMethod == NavigationMethod.Pointer && e.OldFocusedElement is not null)
        {
            e.TryCancel();
        }
    }

    private static void OnExplorerRowLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not Grid row || row.GetVisualAncestors().OfType<Grid>()
                .FirstOrDefault(grid => grid is { Name: "PART_Header", TemplatedParent: TreeViewItem }) is not { } header)
        {
            return;
        }

        // Replace only Fluent's header margin binding, keeping the native disclosure and row states.
        header.Bind(MarginProperty, ExplorerHeaderIndent);
    }

    private static readonly MultiBinding ExplorerHeaderIndent = new()
    {
        Bindings =
        {
            new ReflectionBinding(nameof(TreeViewItem.Level)) { RelativeSource = new(RelativeSourceMode.TemplatedParent) },
            new ReflectionBinding("Bounds.Width") { RelativeSource = new() { AncestorType = typeof(ScrollContentPresenter) } }
        },
        Converter = new FuncMultiValueConverter<object?, Thickness>((IReadOnlyList<object?> values) =>
        {
            const double indentPerLevel = 12;
            // Leave room for the chevron, file icon, name, and dirty marker.
            const double minimumHeaderWidth = 104;
            return values is [int level, double viewportWidth]
                ? new Thickness(Math.Min(level * indentPerLevel, Math.Max(0, viewportWidth - minimumHeaderWidth)), 0, 0, 0)
                : default;
        })
    };

    private async void OnExplorerRowTapped(object? sender, TappedEventArgs e)
    {
        if (_explorerDrag is { IsDragging: true } || e.KeyModifiers != KeyModifiers.None) return;
        if (sender is Control { DataContext: FileExplorerItemViewModel { IsPlaceholder: false } item } &&
            DataContext is MainWindowViewModel viewModel)
        {
            e.Handled = true;
            await viewModel.ActivateFileExplorerItemAsync(item);
        }
    }

    private async void OnExplorerKeyDown(object? sender, KeyEventArgs e)
    {
        TrackExplorerTypeNavigationKey(e);
        if (DataContext is MainWindowViewModel selectionOwner && await HandleExplorerSelectionKeyAsync(e, selectionOwner)) return;
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _explorerRowMenu?.IsOpen != true &&
            DataContext is MainWindowViewModel transferOwner && (transferOwner.HasExplorerTransfer || transferOwner.IsExplorerTransferRunning))
        {
            e.Handled = true;
            transferOwner.CancelExplorerTransferFromKeyboard();
            return;
        }
        if (e.Key is Key.Up or Key.Down && e.KeyModifiers == KeyModifiers.None &&
            TryMovePastExplorerStatus(FindRow(e.Source), e.Key == Key.Down ? 1 : -1))
        {
            e.Handled = true;
            return;
        }
        if (e.Key is Key.PageDown or Key.PageUp && e.KeyModifiers == KeyModifiers.None &&
            TryPageExplorer(e.Key == Key.PageDown ? 1 : -1))
        {
            e.Handled = true;
            return;
        }
        if (FindRow(e.Source) is not { DataContext: FileExplorerItemViewModel { IsPlaceholder: false } item } ||
            DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.X or Key.C &&
            viewModel.StageExplorerTransfer(item, cut: e.Key == Key.X))
        {
            e.Handled = true;
        }
        else if (e is { Key: Key.V, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta } &&
            CaptureExplorerPasteForView(viewModel, item) is { } paste)
        {
            e.Handled = true;
            await paste();
            if (SidebarExplorerTree.IsKeyboardFocusWithin && SidebarExplorerTree.SelectedItems.Count <= 1)
                FocusExplorer(viewModel);
        }
        else if (e is { Key: Key.V, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta } && !viewModel.HasExplorerTransfer)
        {
            e.Handled = true;
            await PasteClipboardForViewAsync(viewModel, item);
        }
        else if (e is { Key: Key.F2, KeyModifiers: KeyModifiers.None } &&
            ReferenceEquals(SidebarExplorerTree.SelectedItem, item) && TopLevel.GetTopLevel(this) is Window renameOwner &&
            viewModel.CaptureExplorerRename(item) is { } rename)
        {
            e.Handled = true;
            await new ExplorerNewScriptWindow(item.FullPath, item.Name, rename).ShowDialog(renameOwner);
        }
        else if (e.Key == ExplorerTrashGesture.Key && e.KeyModifiers == ExplorerTrashGesture.KeyModifiers &&
            ReferenceEquals(SidebarExplorerTree.SelectedItem, item) && TopLevel.GetTopLevel(this) is MainWindow trashOwner &&
            viewModel.CanReviewExplorerTrash(item))
        {
            e.Handled = true;
            await trashOwner.ShowExplorerTrashAsync(item);
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            await viewModel.ActivateFileExplorerItemAsync(item);
        }
        else if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && !item.IsDirectory)
        {
            e.Handled = true;
            await viewModel.PreviewFileExplorerItemAsync(item);
        }
        else if (e.Key == Key.C && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift) &&
            viewModel.CaptureExplorerRow(item) is not null && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            e.Handled = true;
            await CopyExplorerPathTextAsync(clipboard, item.FullPath);
        }
    }

    private static KeyGesture ExplorerTrashGesture { get; } =
        OperatingSystem.IsMacOS() ? new(Key.Back, KeyModifiers.Meta) : new(Key.Delete);

    private bool TryMovePastExplorerStatus(TreeViewItem? current, int direction)
    {
        if (current is null || _explorerRowMenu?.IsOpen == true || DataContext is not MainWindowViewModel owner)
        {
            return false;
        }

        var adjacent = GetExplorerAdjacentRow(current, direction);
        if (adjacent?.DataContext is not FileExplorerItemViewModel { IsPlaceholder: true })
        {
            return false;
        }

        // Fluent tries the adjacent container once; disabled status rows otherwise stop traversal.
        while (adjacent?.DataContext is FileExplorerItemViewModel { IsPlaceholder: true })
        {
            adjacent = GetExplorerAdjacentRow(adjacent, direction);
        }
        if (adjacent is { IsEffectivelyVisible: true, DataContext: FileExplorerItemViewModel item } &&
            owner.CaptureExplorerRow(item) is { } witness)
        {
            TryFocusExplorerNavigationRow(adjacent, item, witness.IsCurrent);
        }
        return true;
    }

    private static TreeViewItem? GetExplorerAdjacentRow(TreeViewItem row, int direction)
    {
        if (direction > 0 && row.IsExpanded && row.ContainerFromIndex(0) is TreeViewItem first)
        {
            return first;
        }

        while (ItemsControl.ItemsControlFromItemContainer(row) is { } parent && parent.IndexFromContainer(row) is >= 0 and var index)
        {
            if (direction < 0)
            {
                if (index == 0)
                {
                    return parent as TreeViewItem;
                }
                var preceding = parent.ContainerFromIndex(index - 1) as TreeViewItem;
                while (preceding is { IsExpanded: true, ItemCount: > 0 } &&
                    preceding.ContainerFromIndex(preceding.ItemCount - 1) is TreeViewItem last)
                {
                    preceding = last;
                }
                return preceding;
            }

            if (index + 1 < parent.ItemCount)
            {
                return parent.ContainerFromIndex(index + 1) as TreeViewItem;
            }
            if (parent is not TreeViewItem branch)
            {
                break;
            }
            row = branch;
        }
        return null;
    }

    private void OnExplorerKeyUp(object? sender, KeyEventArgs e) => _suppressExplorerTypeInput = false;

    private Action? CaptureExplorerKeyboardMenu(Control origin)
    {
        if (_explorerRowMenu?.IsOpen == true ||
            FindRow(origin) is not { DataContext: FileExplorerItemViewModel { IsPlaceholder: false } item } row ||
            DataContext is not MainWindowViewModel owner || owner.CaptureExplorerRow(item) is not { } target)
            return null;
        var selection = SidebarExplorerTree.SelectedItems.Cast<object>().ToArray();
        return () =>
        {
            if (ReferenceEquals(DataContext, owner) && ReferenceEquals(row.DataContext, item) && target.IsCurrent() &&
                selection.SequenceEqual(SidebarExplorerTree.SelectedItems.Cast<object>(), ReferenceEqualityComparer.Instance))
                OpenExplorerRowMenu(row, item, owner, fromPointer: false);
        };
    }

    private void OnExplorerContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var row = FindRow(e.Source);
        if (row?.DataContext is not FileExplorerItemViewModel { IsPlaceholder: false } item || !e.TryGetPosition(row, out _) ||
            DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        e.Handled = OpenExplorerRowMenu(row, item, viewModel, fromPointer: true);
    }

    private bool OpenExplorerRowMenu(TreeViewItem row, FileExplorerItemViewModel item, MainWindowViewModel viewModel, bool fromPointer)
    {
        if (viewModel.CaptureExplorerRow(item) is not { } target || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return false;
        }

        if (_explorerRowMenu?.IsOpen == true)
        {
            return true;
        }
        if (SidebarExplorerTree.SelectedItems.Count > 1)
        {
            if (SidebarExplorerTree.SelectedItems.Contains(item))
                return OpenExplorerSelectionMenu(row, item, viewModel, topLevel, fromPointer);
            SidebarExplorerTree.SelectedItem = item;
        }

        var menu = CreateExplorerRowMenu(row, fromPointer);

        var open = new MenuItem
        {
            Header = item.IsDirectory ? item.IsExpanded ? "Collapse" : "Expand" : "Open",
            IsEnabled = !item.IsDirectory || item.HasChildren
        };
        open.Click += async (_, _) =>
        {
            if (IsCurrent())
            {
                await viewModel.ActivateFileExplorerItemAsync(item);
            }
        };

        var actions = new List<Control> { open };
        if (!item.IsDirectory)
        {
            var preview = new MenuItem { Header = "Preview File", InputGesture = new KeyGesture(Key.Enter,
                OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) };
            preview.Click += async (_, _) =>
            {
                if (IsCurrent())
                {
                    await viewModel.PreviewFileExplorerItemAsync(item);
                }
            };
            actions.Add(preview);
            if (viewModel.CanCompareExplorerGitFile(item) && topLevel is MainWindow gitOwner)
            {
                var compare = new MenuItem { Header = "Compare with Git HEAD..." };
                compare.Click += async (_, _) =>
                {
                    if (IsCurrent()) await gitOwner.ShowExplorerGitComparisonAsync(item,
                        () => target.IsCurrent() && ReferenceEquals(row.DataContext, item),
                        () => target.IsCurrent() && row.Focus(NavigationMethod.Tab));
                };
                actions.Add(compare);
            }
        }
        var useLocation = viewModel.CaptureExplorerRunspaceLocation(item);
        var location = new MenuItem
        {
            Name = "ExplorerUseRunspaceLocationAction",
            Header = item.IsDirectory ? "Use Folder in Runspace" : "Use Containing Folder in Runspace",
            IsEnabled = useLocation is not null
        };
        location.Click += async (_, _) =>
        {
            if (IsCurrent() && useLocation is not null) await useLocation();
        };
        actions.Add(location);

        if (item.IsDirectory && topLevel is Window owner)
        {
            AddCreateAction("New Script…", false);
            AddCreateAction("New Folder…", true);

            void AddCreateAction(string header, bool isDirectory)
            {
                if (viewModel.CaptureNewExplorerEntry(item, isDirectory) is not { } create)
                {
                    return;
                }
                var action = new MenuItem { Header = header };
                action.Click += async (_, _) =>
                {
                    if (IsCurrent())
                    {
                        await new ExplorerNewScriptWindow(item.FullPath, create, isDirectory).ShowDialog(owner);
                    }
                };
                actions.Add(action);
            }
        }

        if (item.IsDirectory && viewModel.CanFindInExplorerFolder && topLevel is MainWindow window)
        {
            var find = new MenuItem { Header = "Find in Folder..." };
            find.Click += async (_, _) =>
            {
                if (IsCurrent())
                {
                    await window.ShowExplorerFolderTextSearchAsync(item, row);
                }
            };
            actions.Add(find);
        }
        if (item.CanCheckSyntax && topLevel is MainWindow problemsOwner)
        {
            var check = new MenuItem { Header = "Check Syntax..." };
            check.Click += async (_, _) =>
            {
                if (IsCurrent())
                    await problemsOwner.ShowExplorerProblemsAsync(item, target.IsCurrent);
            };
            actions.Add(check);
        }

        var transferModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        actions.Add(new Separator());
        AddStageAction("Cut", Key.X, cut: true);
        AddStageAction(item.IsDirectory ? "Copy Folder" : "Copy File", Key.C, cut: false);
        if (CaptureExplorerPasteForView(viewModel, item) is { } paste)
        {
            var pasteAction = new MenuItem
            {
                Header = item.IsDirectory ? "Paste into Folder" : "Paste in Containing Folder",
                InputGesture = new KeyGesture(Key.V, transferModifier)
            };
            pasteAction.Click += async (_, _) =>
            {
                if (IsCurrent())
                    await paste();
            };
            actions.Add(pasteAction);
        }
        if (topLevel is MainWindow)
        {
            var clipboardImport = new MenuItem { Header = "Paste Files from Clipboard..." };
            if (!viewModel.HasExplorerTransfer) clipboardImport.InputGesture = new KeyGesture(Key.V, transferModifier);
            clipboardImport.Click += async (_, _) =>
            {
                if (IsCurrent()) await PasteClipboardForViewAsync(viewModel, item);
            };
            actions.Add(clipboardImport);
        }
        actions.Add(new Separator());

        void AddStageAction(string title, Key key, bool cut)
        {
            var action = new MenuItem { Header = title, InputGesture = new KeyGesture(key, transferModifier) };
            action.Click += (_, _) =>
            {
                if (IsCurrent())
                    viewModel.StageExplorerTransfer(item, cut);
            };
            actions.Add(action);
        }

        var copyGesture = new KeyGesture(Key.C, KeyModifiers.Shift | transferModifier);
        if (topLevel is MainWindow)
            actions.Add(CreateExplorerFileClipboardAction(item.IsDirectory ? "Copy Folder to System Clipboard" : "Copy File to System Clipboard",
                viewModel, [item], IsCurrent, target.IsCurrent));
        actions.Add(CopyAction("Copy Path", item.FullPath, copyGesture));
        actions.Add(CopyAction("Copy Relative Path", target.RelativePath));

        if (topLevel is MainWindow referencesOwner && viewModel.CanFindExplorerFileReferences(item))
        {
            var references = new MenuItem { Name = "ExplorerFindFileReferencesAction", Header = "Find File References..." };
            references.Click += async (_, _) =>
            {
                if (IsCurrent()) await referencesOwner.ShowExplorerFileReferencesAsync(item);
            };
            actions.Add(references);
        }

        if (topLevel is Window renameOwner && viewModel.CaptureExplorerRename(item) is { } rename)
        {
            var action = new MenuItem { Header = "Rename...", InputGesture = new KeyGesture(Key.F2) };
            action.Click += async (_, _) =>
            {
                if (IsCurrent())
                {
                    await new ExplorerNewScriptWindow(item.FullPath, item.Name, rename).ShowDialog(renameOwner);
                }
            };
            actions.Add(action);
        }

        if (topLevel is MainWindow moveOwner)
        {
            var action = new MenuItem { Header = "Move to Folder..." };
            action.Click += async (_, _) =>
            {
                if (IsCurrent())
                {
                    await moveOwner.MoveExplorerItemAsync(item);
                }
            };
            actions.Add(action);
        }

        if (topLevel is Window copyOwner && viewModel.CaptureExplorerDuplicate(item) is { } duplicate)
        {
            var action = new MenuItem { Header = "Duplicate File..." };
            action.Click += async (_, _) =>
            {
                if (IsCurrent())
                {
                    await new ExplorerNewScriptWindow(item.FullPath, duplicate.SuggestedName, duplicate.Duplicate, duplicate: true)
                        .ShowDialog(copyOwner);
                }
            };
            actions.Add(action);
        }

        if (topLevel is MainWindow trashOwner)
        {
            var trash = new MenuItem { Header = "Move to Trash...", InputGesture = ExplorerTrashGesture,
                IsEnabled = viewModel.CanReviewExplorerTrash(item) };
            trash.Click += async (_, _) =>
            {
                if (IsCurrent()) await trashOwner.ShowExplorerTrashAsync(item);
            };
            actions.Add(trash);
        }

        actions.Add(new Separator());
        var refresh = new MenuItem { Header = "Refresh Explorer", IsEnabled = viewModel.RefreshFileExplorerCommand.CanExecute(null) };
        refresh.Click += async (_, _) =>
        {
            if (IsCurrent() && viewModel.RefreshFileExplorerCommand.CanExecute(null))
            {
                await viewModel.RefreshFileExplorerCommand.ExecuteAsync(null);
            }
        };
        actions.Add(refresh);

        ShowExplorerRowMenu(row, menu, actions);
        return true;

        bool IsCurrent() => ReferenceEquals(DataContext, viewModel) && ReferenceEquals(_explorerRowMenu, menu) &&
            ReferenceEquals(row.DataContext, item) && IsEffectivelyVisible && target.IsCurrent();

        MenuItem CopyAction(string header, string text, KeyGesture? gesture = null)
        {
            var copy = new MenuItem { Header = header, InputGesture = gesture };
            copy.Click += async (_, _) =>
            {
                if (IsCurrent() && topLevel.Clipboard is { } clipboard)
                {
                    await CopyExplorerPathTextAsync(clipboard, text);
                }
            };
            return copy;
        }
    }

    private static TreeViewItem? FindRow(object? source) =>
        source as TreeViewItem ?? (source as Control)?.FindAncestorOfType<TreeViewItem>();

    internal void FocusExplorer(MainWindowViewModel viewModel)
    {
        if (!ReferenceEquals(DataContext, viewModel) || !IsEffectivelyVisible)
        {
            return;
        }

        var rows = GetExplorerNavigationRows();
        if (rows.Length == 0)
        {
            if (!(ExplorerNewRootScriptButton.IsEffectivelyVisible && ExplorerNewRootScriptButton.Focus()) &&
                !(ExplorerOpenFolderButton.IsEffectivelyVisible && ExplorerOpenFolderButton.Focus()))
            {
                SidebarExplorerTree.Focus();
            }
            return;
        }

        var selected = viewModel.SelectedFileExplorerItem;
        var target = rows.FirstOrDefault(row => ReferenceEquals(row.DataContext, selected));
        if (target is null && selected is not null && viewModel.GetRelativeExplorerPath(selected) is not null)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            // A collapsed branch can still own the logical selection. Do not open it just to focus a row.
            for (var parent = Path.GetDirectoryName(selected.FullPath); parent is not null; parent = Path.GetDirectoryName(parent))
            {
                target = rows.FirstOrDefault(row => row.DataContext is FileExplorerItemViewModel { IsDirectory: true } item &&
                    string.Equals(item.FullPath, parent, comparison));
                if (target is not null || string.Equals(parent, viewModel.WorkspaceFolderPath, comparison))
                {
                    break;
                }
            }
        }

        if (target is null && SidebarExplorerTree.FindDescendantOfType<ScrollContentPresenter>() is { } viewport)
        {
            target = rows.FirstOrDefault(row => row.TranslatePoint(default, viewport) is { Y: >= 0 } point &&
                point.Y < viewport.Bounds.Height);
        }

        target ??= rows[0];
        if (target.Focus(NavigationMethod.Tab))
        {
            SidebarExplorerTree.SelectedItem = target.DataContext;
            ((Control?)FindExplorerHeader(target) ?? target).BringIntoView();
        }
    }

    private static Grid? FindExplorerHeader(TreeViewItem row) =>
        row.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid =>
            grid.Name == "PART_Header" && ReferenceEquals(grid.TemplatedParent, row));

    internal void FocusRevealedExplorerRow(MainWindowViewModel viewModel, FileExplorerItemViewModel item)
    {
        if (!ReferenceEquals(DataContext, viewModel) || !SidebarExplorerTree.IsEffectivelyVisible ||
            !ReferenceEquals(viewModel.SelectedFileExplorerItem, item) || !ReferenceEquals(SidebarExplorerTree.SelectedItem, item)) return;

        var row = GetExplorerNavigationRows().FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, item));
        if (row?.Focus(NavigationMethod.Tab) == true) ((Control?)FindExplorerHeader(row) ?? row).BringIntoView();
    }

    internal void BringRevealedFileIntoView(FileExplorerItemViewModel item, Func<bool> isCurrent)
    {
        // Let the newly shown sidebar and expanded ancestors realize and arrange their rows.
        Dispatcher.UIThread.Post(() =>
        {
            if (isCurrent() && SidebarExplorerTree.IsEffectivelyVisible &&
                ReferenceEquals(SidebarExplorerTree.SelectedItem, item))
            {
                SidebarExplorerTree.GetVisualDescendants().OfType<TreeViewItem>()
                    .FirstOrDefault(row => ReferenceEquals(row.DataContext, item) && row.IsEffectivelyVisible)
                    ?.BringIntoView();
            }
        }, DispatcherPriority.Loaded);
    }
}
