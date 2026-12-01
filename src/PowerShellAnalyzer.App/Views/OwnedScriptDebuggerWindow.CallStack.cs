using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private FrameMenu? _ownedFrameMenu;

    private void ConfigureOwnedCallStack()
    {
        OwnedDebugFrames.AddHandler(KeyDownEvent, OnOwnedFrameKeyDown, RoutingStrategies.Tunnel);
        OwnedDebugFrames.AddHandler(ContextRequestedEvent, (sender, e) =>
        {
            if (e.TryGetPosition(OwnedDebugFrames, out _) && e.Source is Control origin)
            {
                e.Handled = ShowOwnedFrameMenu(origin as DataGridRow ?? origin.FindAncestorOfType<DataGridRow>(), pointer: true);
            }
        }, RoutingStrategies.Bubble);
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty)
            {
                SyncOwnedFrameMenu();
            }
        };
    }

    private async void OnOwnedFrameKeyDown(object? sender, KeyEventArgs e)
    {
        if (!OwnedDebugFrames.IsKeyboardFocusWithin || _debuggerOwner is not { } owner ||
            !ReferenceEquals(OwnedDebugFrames.ItemsSource, owner.Frames))
        {
            return;
        }

        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } &&
            OwnedDebugFrames.SelectedItem is OwnedScriptDebuggerViewModel.Frame selected)
        {
            e.Handled = ShowFrameSource(owner, selected);
        }
        else if (e is { Key: Key.F10, KeyModifiers: KeyModifiers.Shift } or { Key: Key.Apps, KeyModifiers: KeyModifiers.None })
        {
            var row = OwnedDebugFrames.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(candidate =>
                ReferenceEquals(candidate.DataContext, OwnedDebugFrames.SelectedItem) && candidate.IsEffectivelyVisible);
            e.Handled = ShowOwnedFrameMenu(row, pointer: false);
        }
        else if (e.Key == Key.C && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift) &&
            owner.StopId is { } stop && owner.CopyCapturedCallStack(owner.Frames, stop) is { } capture && Clipboard is { } clipboard)
        {
            e.Handled = true;
            await clipboard.SetTextAsync(capture);
        }
    }

    private bool ShowOwnedFrameMenu(DataGridRow? row, bool pointer)
    {
        if (_debuggerOwner is not { } owner || row?.DataContext is not OwnedScriptDebuggerViewModel.Frame frame ||
            _ownedFrameMenu is not null || row.ContextMenu is not null)
        {
            return false;
        }

        var menu = new ContextMenu { Placement = pointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        var originFocus = FocusManager?.GetFocusedElement();
        var context = new FrameMenu(owner, owner.Frames, frame, row, menu);
        if (!IsCurrent(context))
        {
            return false;
        }

        var view = new MenuItem { Header = "Show Captured Source", IsEnabled = frame.Excerpt is not null, StaysOpenOnClick = true };
        view.Click += (_, _) =>
        {
            var current = IsOpenContext();
            var selection = owner.SelectedFrame;
            menu.Close();
            if (current)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    var currentFocus = FocusManager?.GetFocusedElement();
                    if (_ownedFrameMenu is null && IsCurrent(context) && ReferenceEquals(selection, owner.SelectedFrame) &&
                        (currentFocus is null or TopLevel || ReferenceEquals(currentFocus, originFocus) || OwnedDebugFrames.IsKeyboardFocusWithin))
                    {
                        ShowFrameSource(owner, frame);
                    }
                }, DispatcherPriority.Background);
            }
        };
        menu.Items.Add(view);
        AddCopy("Copy Frame", () => owner.CopyPointedFrameDetails(frame));
        AddCopy("Copy Captured Call Stack", () => owner.CopyCapturedCallStack(context.Frames, frame.StopId));
        _ownedFrameMenu = context;
        row.DetachedFromVisualTree += RetireDetached;
        row.DataContextChanged += RetireRebound;
        menu.Closed += (_, _) => Release();
        row.ContextMenu = menu;
        menu.Open(row);
        if (menu.IsOpen)
        {
            return true;
        }
        Release();
        return false;

        void Release()
        {
            row.DetachedFromVisualTree -= RetireDetached;
            row.DataContextChanged -= RetireRebound;
            if (ReferenceEquals(row.ContextMenu, menu))
            {
                row.ClearValue(ContextMenuProperty);
            }
            if (ReferenceEquals(_ownedFrameMenu, context))
            {
                _ownedFrameMenu = null;
            }
        }

        bool IsOpenContext() => ReferenceEquals(_ownedFrameMenu, context) && menu.IsOpen && IsCurrent(context);
        void RetireDetached(object? sender, VisualTreeAttachmentEventArgs e) => menu.Close();
        void RetireRebound(object? sender, EventArgs e) => menu.Close();
        void AddCopy(string title, Func<string?> read)
        {
            var item = new MenuItem { Header = title, StaysOpenOnClick = true };
            item.Click += async (_, _) =>
            {
                if (IsOpenContext() && read() is { } capture && Clipboard is { } clipboard)
                {
                    var copy = clipboard.SetTextAsync(capture);
                    menu.Close();
                    await copy;
                }
            };
            menu.Items.Add(item);
        }
    }

    private bool IsCurrent(FrameMenu context) => IsVisible && OwnedDebugFrames.IsEffectivelyVisible &&
        ReferenceEquals(_debuggerOwner, context.Owner) && ReferenceEquals(OwnedDebugFrames.ItemsSource, context.Frames) &&
        ReferenceEquals(context.Owner.Frames, context.Frames) && ReferenceEquals(context.Row.DataContext, context.Frame) &&
        ReferenceEquals(context.Row.FindAncestorOfType<DataGrid>(), OwnedDebugFrames) && context.Row.IsEffectivelyVisible &&
        context.Owner.OwnsCapturedFrame(context.Frame);

    private void SyncOwnedFrameMenu()
    {
        if (_ownedFrameMenu is { } open && !IsCurrent(open))
        {
            open.Menu.Close();
        }
    }

    private bool ShowFrameSource(OwnedScriptDebuggerViewModel owner, OwnedScriptDebuggerViewModel.Frame frame)
    {
        if (frame.Excerpt is null || !ReferenceEquals(_debuggerOwner, owner) || !owner.OwnsCapturedFrame(frame))
        {
            return false;
        }

        owner.SelectedFrame = frame;
        if (ReferenceEquals(owner.SelectedFrame, frame) && owner.OwnsCapturedFrame(frame) &&
            owner.SourceExcerpt is { } source && ReferenceEquals(OwnedDebugSource.Excerpt, source) &&
            OwnedDebugSource.TextArea.Focus(NavigationMethod.Tab))
        {
            OwnedDebugSource.RevealMarkedLocation(moveCaret: true);
        }
        return true;
    }

    private sealed record FrameMenu(OwnedScriptDebuggerViewModel Owner, IReadOnlyList<OwnedScriptDebuggerViewModel.Frame> Frames,
        OwnedScriptDebuggerViewModel.Frame Frame, DataGridRow Row, ContextMenu Menu);
}
