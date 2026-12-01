using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    private WatchMenuTarget? _watchMenuTarget;

    private async void OnCopyWatchKeyDown(object? sender, KeyEventArgs e)
    {
        var details = e.Key == Key.C &&
            e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift);
        if ((!details && (e.Key is not (Key.C or Key.Insert) || e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta))) ||
            sender is not Control { IsEffectivelyVisible: true, IsKeyboardFocusWithin: true } list)
        {
            return;
        }

        e.Handled = true;
        if (TryGetFocusedWatch(list, e.Source, out var runspace) is { } entry)
        {
            await CopyWatchAsync(WatchClipboardCapture.From(entry), details);
        }
    }

    private DebuggerWatchEntryViewModel? TryGetFocusedWatch(Control list, object? source, out RunspaceTabViewModel? owner)
    {
        owner = null;
        if (_owner?.SelectedRunspace is not { IsWatchResumePending: false, SelectedWatchEntry: { } entry } runspace ||
            !IsCurrentWatchList(list, runspace, entry) ||
            !ReferenceEquals(ReferenceEquals(list, WatchList) ? WatchList.SelectedItem : PinnedWatchList.SelectedItem, entry))
        {
            return null;
        }

        if (source is Visual origin && origin.GetSelfAndVisualAncestors()
                .OfType<Control>().FirstOrDefault(control => control is DataGridRow or ListBoxItem) is { } row &&
            !ReferenceEquals(row.DataContext, entry))
        {
            return null;
        }

        owner = runspace;
        return entry;
    }

    private async void OnCopyWatchMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || GetCurrentWatchMenu(item) is not { } opened ||
            opened.Entry.WatchRequestVersion != opened.RequestVersion ||
            WatchClipboardCapture.From(opened.Entry) != opened.Capture)
        {
            return;
        }

        await CopyWatchAsync(opened.Capture, details: item.Name == "CopyWatchDetailsAction");
    }

    private void OnToggleWatchEnabledClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item && GetCurrentWatchMenu(item) is { } opened &&
            opened.Entry.IsEnabled == opened.WasEnabled && opened.Entry.Expression == opened.Capture.Expression)
        {
            _owner?.SetWatchEnabled(opened.Runspace, opened.Entry, !opened.WasEnabled);
        }
    }

    private WatchMenuTarget? GetCurrentWatchMenu(MenuItem item) =>
        _watchMenuTarget is { } opened && ReferenceEquals(_openWatchActions, opened.Flyout) && opened.Flyout.IsOpen &&
        opened.Flyout.Items.Contains(item) && ReferenceEquals(opened.Flyout.Target, opened.Button) &&
        ReferenceEquals(opened.Button.DataContext, opened.Entry) && opened.Button.IsEffectivelyVisible &&
        IsCurrentWatchList(opened.Button.Name == "PinnedWatchActionsButton" ? PinnedWatchList : WatchList, opened.Runspace, opened.Entry) &&
        opened.Runspace.WatchContextVersion == opened.ContextVersion ? opened : null;

    private bool IsCurrentWatchList(Control list, RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel entry) =>
        IsEffectivelyVisible && list.IsEffectivelyVisible && ReferenceEquals(_owner?.SelectedRunspace, runspace) &&
        ReferenceEquals(_watchRunspace, runspace) && !runspace.IsWatchResumePending && runspace.WatchEntries.Contains(entry) &&
        (ReferenceEquals(list, WatchList) && ReferenceEquals(WatchList.ItemsSource, runspace.VisibleWatchEntries) &&
         runspace.VisibleWatchEntries.Contains(entry) ||
         ReferenceEquals(list, PinnedWatchList) && ReferenceEquals(PinnedWatchList.ItemsSource, runspace.PinnedWatchEntries) &&
         runspace.PinnedWatchEntries.Contains(entry));

    private async Task CopyWatchAsync(WatchClipboardCapture capture, bool details)
    {
        if ((details ? capture.FormatDetails() : capture.Value) is { } text && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    private sealed record WatchMenuTarget(MenuFlyout Flyout, Button Button, RunspaceTabViewModel Runspace, DebuggerWatchEntryViewModel Entry,
        long ContextVersion, long RequestVersion, bool WasEnabled, WatchClipboardCapture Capture);

    private readonly record struct WatchClipboardCapture(string Expression, string State, string Source, string TypeName, string? Value,
        string? Error, bool IsStale)
    {
        public string ValueCaption => IsStale ? "Last value" : "Value";

        public static WatchClipboardCapture From(DebuggerWatchEntryViewModel entry)
        {
            var (value, error) = entry.GetCapturedCopyText();
            return new(entry.Expression, entry.StateText, entry.SourceText, entry.TypeName, value, error, entry.IsStale);
        }

        public string FormatDetails()
        {
            var lines = new List<string> { $"Expression: {Expression}", $"State: {State}", $"Source: {Source}" };
            if (Value is not null)
            {
                if (!string.IsNullOrEmpty(TypeName))
                {
                    lines.Add($"Type: {TypeName}");
                }
                lines.Add($"{ValueCaption}: {Value}");
            }
            else if (Error is not null)
            {
                lines.Add($"Error: {Error}");
            }
            return string.Join(Environment.NewLine, lines);
        }
    }
}
