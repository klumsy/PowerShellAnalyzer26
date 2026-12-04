using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView
{
    private readonly DispatcherTimer _explorerDragScroll = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private ExplorerDrag? _explorerDrag;
    private bool _explorerMultipleAtPress;

    private void ConfigureExplorerDrag()
    {
        SidebarExplorerTree.AddHandler(PointerPressedEvent, OnExplorerBatchDragPressed, RoutingStrategies.Tunnel);
        SidebarExplorerTree.AddHandler(PointerPressedEvent, OnExplorerDragPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnExplorerDragMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnExplorerDragReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerCaptureLost += OnExplorerDragCaptureLost;
        SidebarExplorerTree.DetachedFromVisualTree += (_, _) => EndExplorerDrag();
        _explorerDragScroll.Tick += OnExplorerDragScroll;
    }

    private void OnExplorerBatchDragPressed(object? sender, PointerPressedEventArgs e)
    {
        var row = FindExplorerDragRow(e.Source);
        var item = row?.DataContext as FileExplorerItemViewModel;
        _explorerMultipleAtPress = item is not null && SidebarExplorerTree.SelectedItems.Count > 1 &&
            SidebarExplorerTree.SelectedItems.Contains(item);
        if (!_explorerMultipleAtPress || e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.None ||
            e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            row is null || item is not { IsPlaceholder: false } || DataContext is not MainWindowViewModel owner ||
            TopLevel.GetTopLevel(this) is not { } root || CaptureExplorerSelection(owner) is not { } batch)
            return;

        var version = _explorerSelectionVersion;
        if (owner.CaptureExplorerDragMove(batch.Items, batch.IsCurrent,
                () => version == _explorerSelectionVersion && ReferenceEquals(DataContext, owner)) is not { } move)
            return;

        EndExplorerDrag();
        // Hold the native selection until we can distinguish a drag from a plain tap.
        e.Pointer.Capture(this);
        if (!ReferenceEquals(e.Pointer.Captured, this)) return;
        _explorerDrag = new(e.Pointer, this, root, row, item, owner, move, e.GetPosition(root), batch);
        e.Handled = true;
    }

    private void OnExplorerDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_explorerMultipleAtPress || e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.None ||
            e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            e.Pointer.Captured is not Control initialCapture ||
            FindExplorerDragRow(e.Source) is not { DataContext: FileExplorerItemViewModel { IsPlaceholder: false } item } row ||
            DataContext is not MainWindowViewModel owner || owner.CaptureExplorerMove(item, dragging: true) is not { } move ||
            TopLevel.GetTopLevel(this) is not { } root)
            return;

        EndExplorerDrag();
        _explorerDrag = new(e.Pointer, initialCapture, root, row, item, owner, move, e.GetPosition(root));
        initialCapture.PointerCaptureLost += OnExplorerDragCaptureLost;
    }

    private void OnExplorerDragMoved(object? sender, PointerEventArgs e)
    {
        if (_explorerDrag is not { } drag || !ReferenceEquals(e.Pointer, drag.Pointer)) return;
        if (!IsCurrentExplorerDrag(drag) || e.KeyModifiers != KeyModifiers.None ||
            !e.GetCurrentPoint(drag.Root).Properties.IsLeftButtonPressed)
        {
            EndExplorerDrag();
            return;
        }

        drag.Position = e.GetPosition(drag.Root);
        if (!drag.IsDragging)
        {
            var delta = drag.Position - drag.Origin;
            if (delta.X * delta.X + delta.Y * delta.Y < 36) return;

            // Leave short taps and the native disclosure chevron alone.
            if (!ReferenceEquals(drag.InitialCapture, this)) drag.InitialCapture.PointerCaptureLost -= OnExplorerDragCaptureLost;
            drag.IsDragging = true;
            drag.Pointer.Capture(this);
            if (!ReferenceEquals(drag.Pointer.Captured, this))
            {
                EndExplorerDrag();
                return;
            }
            drag.Source.Classes.Add("explorer-drag-source");
            drag.Root.AddHandler(KeyDownEvent, OnExplorerDragKeyDown, RoutingStrategies.Tunnel);
            drag.ToolTips = SetValue(ToolTip.ServiceEnabledProperty, false, BindingPriority.Animation);
            foreach (var control in this.GetVisualDescendants().OfType<Control>().Where(ToolTip.GetIsOpen).ToArray())
                control.SetCurrentValue(ToolTip.IsOpenProperty, false);
            _explorerDragScroll.Start();
        }
        e.Handled = true;
        SetExplorerDropHint(drag, FindExplorerDrop(drag));
    }

    private async void OnExplorerDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_explorerDrag is not { } drag || !ReferenceEquals(e.Pointer, drag.Pointer) ||
            e.InitialPressMouseButton != MouseButton.Left)
            return;

        drag.Position = e.GetPosition(drag.Root);
        var tap = drag.Batch is not null && !drag.IsDragging && e.KeyModifiers == KeyModifiers.None &&
            IsCurrentExplorerDrag(drag) && ReferenceEquals(FindExplorerDragRow(drag.Root.InputHitTest(drag.Position)), drag.Source);
        var drop = drag.IsDragging && e.KeyModifiers == KeyModifiers.None && IsCurrentExplorerDrag(drag)
            ? FindExplorerDrop(drag) : null;
        // Only commit the destination we actually highlighted, not a row that shifted under the pointer.
        var target = drop == drag.Target ? drop : null;
        e.Handled |= drag.IsDragging || drag.Batch is not null;
        EndExplorerDrag();
        if (tap)
        {
            SidebarExplorerTree.SelectedItem = drag.Item;
            drag.Source.FindAncestorOfType<TreeViewItem>()?.Focus(NavigationMethod.Pointer);
            await drag.Owner.ActivateFileExplorerItemAsync(drag.Item);
            return;
        }
        if (target is { } selected && drag.Move.IsCurrent())
        {
            if (selected.Control is DocumentAreaView editor)
                await OpenExplorerEditorDropAsync(drag, editor);
            else if (selected.Folder is { } folder)
            {
                var error = await drag.Move.Apply(folder);
                if (error is not null && ReferenceEquals(DataContext, drag.Owner) && drag.Owner.WorkspaceFolderPath == drag.Move.Root)
                    drag.Owner.StatusText = error;
            }
        }
    }

    private async Task OpenExplorerEditorDropAsync(ExplorerDrag drag, DocumentAreaView area)
    {
        var owner = drag.Owner;
        if (owner.CaptureExplorerRow(drag.Item) is not { } row) return;
        var focus = drag.Root.FocusManager?.GetFocusedElement();
        var selection = _explorerSelectionVersion;
        var opened = await owner.OpenExplorerSelectionAsync(drag.Batch?.Items ?? [drag.Item], drag.Item,
            () => selection == _explorerSelectionVersion && EditorIsCurrent() && row.IsCurrent() && drag.Batch?.IsCurrent() != false);
        if (opened is null) return;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var currentFocus = drag.Root.FocusManager?.GetFocusedElement();
            if (EditorIsCurrent() && ReferenceEquals(opened, owner.SelectedDocument) &&
                (ReferenceEquals(currentFocus, focus) || currentFocus is null or TopLevel))
                area.FocusActiveEditor();
        }, DispatcherPriority.Loaded);

        bool EditorIsCurrent() => ReferenceEquals(DataContext, owner) && area.IsEffectivelyVisible &&
            ReferenceEquals(area.DataContext, owner) && ReferenceEquals(TopLevel.GetTopLevel(area), drag.Root);
    }

    private void OnExplorerDragKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _explorerDrag is { IsDragging: true })
        {
            e.Handled = true;
            EndExplorerDrag();
        }
    }

    private void OnExplorerDragCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_explorerDrag is { } drag && ReferenceEquals(drag.Pointer, e.Pointer) &&
            ReferenceEquals(drag.IsDragging ? this : drag.InitialCapture, e.Source))
            EndExplorerDrag();
    }

    private void OnExplorerDragScroll(object? sender, EventArgs e)
    {
        if (_explorerDrag is not { IsDragging: true } drag || !IsCurrentExplorerDrag(drag))
        {
            EndExplorerDrag();
            return;
        }
        var scroll = SidebarExplorerTree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (scroll is not null && scroll.TranslatePoint(default, drag.Root) is { } origin)
        {
            var position = drag.Position - origin;
            const double edge = 22;
            if (position.X >= 0 && position.X < scroll.Bounds.Width && position.Y >= 0 && position.Y < scroll.Bounds.Height)
            {
                if (position.Y < edge) scroll.LineUp();
                else if (position.Y > scroll.Bounds.Height - edge) scroll.LineDown();
            }
        }
        SetExplorerDropHint(drag, FindExplorerDrop(drag));
    }

    private bool IsCurrentExplorerDrag(ExplorerDrag drag) =>
        ReferenceEquals(DataContext, drag.Owner) && IsEffectivelyVisible && SidebarExplorerTree.IsEffectivelyVisible &&
        ReferenceEquals(TopLevel.GetTopLevel(this), drag.Root) && ReferenceEquals(drag.Source.DataContext, drag.Item) &&
        ReferenceEquals(drag.Pointer.Captured, drag.IsDragging ? this : drag.InitialCapture) && drag.Move.IsCurrent();

    private ExplorerDrop? FindExplorerDrop(ExplorerDrag drag)
    {
        if (ExplorerWorkspacePath.IsEffectivelyVisible && ExplorerWorkspacePath.TranslatePoint(default, drag.Root) is { } rootPath &&
            new Rect(rootPath, ExplorerWorkspacePath.Bounds.Size).Contains(drag.Position) && drag.Move.CanMoveTo(drag.Move.Root))
            return new(ExplorerWorkspacePath, drag.Move.Root);

        var hit = drag.Root.InputHitTest(drag.Position);
        if (drag.CanDropOnEditor && drag.Owner.CanOpenExplorerSelection && drag.Root is MainWindow && hit is Visual visual &&
            visual.FindAncestorOfType<DocumentAreaView>(includeSelf: true) is { IsEffectivelyVisible: true } editor &&
            ReferenceEquals(editor.DataContext, drag.Owner))
            return new(editor, null);

        return FindExplorerDragRow(hit) is { DataContext: FileExplorerItemViewModel { IsDirectory: true, IsPlaceholder: false } folder } row &&
            SidebarExplorerTree.IsVisualAncestorOf(row) && drag.Owner.CaptureExplorerRow(folder) is not null && drag.Move.CanMoveTo(folder.FullPath)
            ? new(row, folder.FullPath) : null;
    }

    private static Grid? FindExplorerDragRow(object? hit) => (hit as Visual)?.GetSelfAndVisualAncestors()
        .OfType<Grid>().FirstOrDefault(grid => grid.Classes.Contains("explorer-row"));

    private static void SetExplorerDropHint(ExplorerDrag drag, ExplorerDrop? target)
    {
        if (drag.Target == target) return;
        if (drag.Target is { Folder: not null } previous)
            previous.Control.Classes.Remove("explorer-drop-target");
        if (drag.Root is MainWindow window && (drag.Target?.Control is DocumentAreaView || target?.Control is DocumentAreaView))
            window.SetExplorerEditorDropHint(target?.Control is DocumentAreaView ? drag.EditorDropLabel : null);
        drag.Target = target;
        if (target is { Folder: not null })
            target.Control.Classes.Add("explorer-drop-target");
    }

    private void EndExplorerDrag()
    {
        _explorerDragScroll.Stop();
        if (_explorerDrag is not { } drag) return;
        _explorerDrag = null;
        if (!ReferenceEquals(drag.InitialCapture, this)) drag.InitialCapture.PointerCaptureLost -= OnExplorerDragCaptureLost;
        drag.Root.RemoveHandler(KeyDownEvent, OnExplorerDragKeyDown);
        if (ReferenceEquals(drag.Pointer.Captured, this)) drag.Pointer.Capture(null);
        if (!drag.IsDragging) return;
        SetExplorerDropHint(drag, null);
        drag.Source.Classes.Remove("explorer-drag-source");
        drag.ToolTips?.Dispose();
    }

    private sealed record ExplorerDrop(Control Control, string? Folder);

    private sealed record ExplorerDrag(IPointer Pointer, Control InitialCapture, TopLevel Root, Grid Source,
        FileExplorerItemViewModel Item, MainWindowViewModel Owner, MainWindowViewModel.ExplorerMoveTarget Move, Point Origin,
        ExplorerSelection? Batch = null)
    {
        public bool CanDropOnEditor => Batch is null ? !Item.IsDirectory :
            Batch.Items.Length <= MainWindowViewModel.ExplorerOpenLimit && Batch.Items.All(item => !item.IsDirectory);
        public string EditorDropLabel => Batch is null ? Item.Name : $"{Batch.Items.Length} selected files";
        public Point Position { get; set; }
        public bool IsDragging { get; set; }
        public ExplorerDrop? Target { get; set; }
        public IDisposable? ToolTips { get; set; }
    }
}
