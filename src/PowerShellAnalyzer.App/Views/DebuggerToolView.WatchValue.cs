using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    private Flyout _watchValueFlyout = null!;
    private StackPanel _watchValueContent = null!;
    private TextBox _watchValueBox = null!;
    private WatchValuePresentation? _watchValue;
    private bool _restoreWatchValueFocus;

    private void ConfigureWatchValue()
    {
        _watchValueFlyout = (Flyout)Resources["WatchValueFlyout"]!;
        _watchValueContent = (StackPanel)_watchValueFlyout.Content!;
        _watchValueBox = _watchValueContent.GetLogicalDescendants().OfType<TextBox>().Single();
        _watchValueContent.AddHandler(KeyDownEvent, OnWatchValueKeyDown, RoutingStrategies.Tunnel);
        _watchValueFlyout.Opened += (_, _) =>
        {
            var opening = _watchValue;
            Dispatcher.UIThread.Post(() =>
            {
                if (opening is not null && ReferenceEquals(_watchValue, opening) && IsCurrentWatchValue(opening))
                {
                    _watchValueBox.Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Loaded);
        };
        _watchValueFlyout.Closed += (_, _) => ReleaseWatchValue();
        WatchList.AddHandler(KeyDownEvent, OnViewWatchValueKeyDown, RoutingStrategies.Tunnel);
        PinnedWatchList.AddHandler(KeyDownEvent, OnViewWatchValueKeyDown, RoutingStrategies.Tunnel);
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && !IsVisible)
            {
                _watchValueFlyout.Hide();
            }
        };
    }

    private void OnViewWatchValueKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is not { Key: Key.Enter, KeyModifiers: KeyModifiers.None } ||
            sender is not Control { IsKeyboardFocusWithin: true } list ||
            e.Source is not Control origin || origin.GetSelfAndVisualAncestors().OfType<Button>().Any() ||
            TryGetFocusedWatch(list, origin, out var owner) is not { } entry || owner is null ||
            list.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button.Name is "WatchRowActionsButton" or "PinnedWatchActionsButton" && ReferenceEquals(button.DataContext, entry)) is not { } anchor)
        {
            return;
        }

        e.Handled = ShowWatchValue(new(list, anchor, origin, owner, entry, entry, owner.WatchContextVersion,
            entry.WatchRequestVersion, WatchClipboardCapture.From(entry)));
    }

    private void OnViewWatchValueClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || GetCurrentWatchMenu(item) is not { } opened)
        {
            return;
        }

        var anchor = opened.Button;
        var list = anchor.Name == "PinnedWatchActionsButton" ? (Control)PinnedWatchList : WatchList;
        var presentation = new WatchValuePresentation(list, anchor, anchor, opened.Runspace, opened.Entry,
            opened.Runspace.SelectedWatchEntry, opened.ContextVersion, opened.RequestVersion, opened.Capture);
        // Let the menu release its popup and restore focus before opening a second one.
        Dispatcher.UIThread.Post(() =>
        {
            if (_openWatchActions is null)
            {
                ShowWatchValue(presentation);
            }
        }, DispatcherPriority.Background);
    }

    private void OnWatchHistoryClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || GetCurrentWatchMenu(item) is not { } opened ||
            opened.Entry.Expression != opened.Capture.Expression) return;

        var list = opened.Button.Name == "PinnedWatchActionsButton" ? (Control)PinnedWatchList : WatchList;
        Dispatcher.UIThread.Post(async () =>
        {
            if (_openWatchActions is not null || !IsCurrentWatchList(list, opened.Runspace, opened.Entry) ||
                opened.Entry.Expression != opened.Capture.Expression || opened.Runspace.WatchContextVersion != opened.ContextVersion ||
                TopLevel.GetTopLevel(this) is not Window { IsVisible: true } owner ||
                opened.Entry.History.Capture(opened.Entry.Expression) is not { } history) return;
            await new DebuggerWatchHistoryWindow(history).ShowDialog(owner);
            if (IsCurrentWatchList(list, opened.Runspace, opened.Entry)) list.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Background);
    }

    private bool ShowWatchValue(WatchValuePresentation presentation)
    {
        if (_watchValue is not null || !IsCurrentWatchValue(presentation) ||
            (presentation.Capture.Value ?? presentation.Capture.Error) is not { } text)
        {
            return false;
        }

        _watchValue = presentation;
        var capture = presentation.Capture;
        SetWatchValueHeader("WatchValueCaption", capture.Value is not null ? capture.ValueCaption : capture.IsStale ? "Last error" : "Error");
        SetWatchValueHeader("WatchValueExpression", capture.Expression);
        SetWatchValueHeader("WatchValueSource", string.IsNullOrEmpty(capture.TypeName) ? capture.Source : $"{capture.Source}  |  {capture.TypeName}");
        _watchValueBox.Text = text;
        _watchValueBox.CaretIndex = 0;
        presentation.Entry.PropertyChanged += OnWatchValueEntryChanged;
        presentation.Owner.WatchEntries.CollectionChanged += OnWatchValueCollectionChanged;
        presentation.Owner.PinnedWatchEntries.CollectionChanged += OnWatchValueCollectionChanged;
        presentation.Anchor.DataContextChanged += OnWatchValueAnchorChanged;
        presentation.Anchor.DetachedFromVisualTree += OnWatchValueAnchorDetached;
        _watchValueFlyout.ShowAt(presentation.Anchor);
        if (!_watchValueFlyout.IsOpen)
        {
            ReleaseWatchValue();
            return false;
        }
        return true;
    }

    private void SetWatchValueHeader(string name, string? text) => _watchValueContent.GetLogicalDescendants().OfType<TextBlock>()
        .Single(header => header.Name == name).Text = text;

    private bool IsCurrentWatchValue(WatchValuePresentation value) =>
        IsCurrentWatchList(value.List, value.Owner, value.Entry) && value.Anchor.IsEffectivelyVisible &&
        value.Anchor.IsAttachedToVisualTree() && ReferenceEquals(value.Anchor.DataContext, value.Entry) &&
        (ReferenceEquals(value.List, WatchList) ? value.Owner.IsDebuggerWatchExpanded : value.Owner.IsDebuggerPinnedWatchesExpanded) &&
        ReferenceEquals(value.Owner.SelectedWatchEntry, value.Selection) &&
        value.Owner.WatchContextVersion == value.ContextVersion && value.Entry.WatchRequestVersion == value.RequestVersion &&
        WatchClipboardCapture.From(value.Entry) == value.Capture;

    private void OnWatchValueEntryChanged(object? sender, PropertyChangedEventArgs e) => ValidateWatchValue();
    private void OnWatchValueCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => ValidateWatchValue();
    private void OnWatchValueAnchorChanged(object? sender, EventArgs e) => ValidateWatchValue();
    private void OnWatchValueAnchorDetached(object? sender, VisualTreeAttachmentEventArgs e) => _watchValueFlyout.Hide();

    private void ValidateWatchValue()
    {
        if (_watchValue is { } value && !IsCurrentWatchValue(value))
        {
            _watchValueFlyout.Hide();
        }
    }

    private void OnWatchValueKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            CloseWatchValue();
        }
    }

    private void OnCloseWatchValueClick(object? sender, RoutedEventArgs e) => CloseWatchValue();

    private void CloseWatchValue()
    {
        _restoreWatchValueFocus = true;
        _watchValueFlyout.Hide();
    }

    private void ReleaseWatchValue()
    {
        var old = _watchValue;
        var restore = _restoreWatchValueFocus;
        _watchValue = null;
        _restoreWatchValueFocus = false;
        if (old is null)
        {
            return;
        }
        old.Entry.PropertyChanged -= OnWatchValueEntryChanged;
        old.Owner.WatchEntries.CollectionChanged -= OnWatchValueCollectionChanged;
        old.Owner.PinnedWatchEntries.CollectionChanged -= OnWatchValueCollectionChanged;
        old.Anchor.DataContextChanged -= OnWatchValueAnchorChanged;
        old.Anchor.DetachedFromVisualTree -= OnWatchValueAnchorDetached;
        _watchValueBox.Text = null;
        SetWatchValueHeader("WatchValueCaption", null);
        SetWatchValueHeader("WatchValueExpression", null);
        SetWatchValueHeader("WatchValueSource", null);
        if (restore)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_watchValue is null && IsCurrentWatchValue(old) && TopLevel.GetTopLevel(this) is Window { IsActive: true } window &&
                    (window.FocusManager?.GetFocusedElement() is null or TopLevel || old.Anchor.IsFocused))
                {
                    old.Origin.Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private sealed record WatchValuePresentation(Control List, Button Anchor, Control Origin, RunspaceTabViewModel Owner,
        DebuggerWatchEntryViewModel Entry, DebuggerWatchEntryViewModel? Selection, long ContextVersion, long RequestVersion,
        WatchClipboardCapture Capture);
}
