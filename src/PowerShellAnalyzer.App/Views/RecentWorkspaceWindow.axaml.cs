using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RecentWorkspaceWindow : Window
{
    private readonly MainWindowViewModel _ownerModel = null!;
    private CancellationTokenSource? _openRequest;
    private bool _closed;

    public RecentWorkspaceWindow() => InitializeComponent();

    internal RecentWorkspaceWindow(MainWindowViewModel ownerModel) : this()
    {
        _ownerModel = ownerModel;
        Opened += (_, _) => RecentQuery.Focus();
        Closed += (_, _) =>
        {
            _closed = true;
            _ownerModel.PropertyChanged -= OnOwnerPropertyChanged;
            _openRequest?.Cancel();
        };
        _ownerModel.PropertyChanged += OnOwnerPropertyChanged;
        RecentQuery.TextChanged += (_, _) => RefreshRows();
        RecentResults.SelectionChanged += (_, _) => UpdateActions();
        AddHandler(KeyDownEvent, OnPickerKeyDown, RoutingStrategies.Tunnel);
        RefreshRows();
    }

    private void OnOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.RecentWorkspacePaths)) RefreshRows();
    }

    private void RefreshRows()
    {
        var selected = (RecentResults.SelectedItem as RecentWorkspaceRow)?.Entry;
        var query = RecentQuery.Text?.Trim();
        var rows = _ownerModel.RecentWorkspacePaths
            .Where(row => string.IsNullOrEmpty(query) || row.Path.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(row => new RecentWorkspaceRow(row)).ToArray();
        RecentResults.ItemsSource = rows;
        RecentResults.SelectedItem = rows.FirstOrDefault(row => row.Entry == selected) ?? rows.FirstOrDefault();
        RecentStatus.Text = !_ownerModel.HasRecentWorkspacePaths ? "Previously opened files and folders will appear here."
            : rows.Length == 0 ? "No recent paths match this filter."
            : "Up / Down to select, Enter to open, Esc to cancel.";
        UpdateActions();
    }

    private void UpdateActions()
    {
        OpenRecentButton.IsEnabled = ForgetRecentButton.IsEnabled = _openRequest is null && RecentResults.SelectedIndex >= 0;
        ClearRecentButton.IsEnabled = _openRequest is null && _ownerModel.HasRecentWorkspacePaths;
    }

    private async void OnPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(false);
        }
        else if (e.Key == Key.Enter && (RecentQuery.IsFocused || RecentResults.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            await OpenSelectedAsync();
        }
        else if (RecentQuery.IsFocused && e.Key is Key.Up or Key.Down && RecentResults.ItemCount > 0)
        {
            e.Handled = true;
            RecentResults.SelectedIndex = Math.Clamp(RecentResults.SelectedIndex + (e.Key == Key.Down ? 1 : -1),
                0, RecentResults.ItemCount - 1);
            RecentResults.ScrollIntoView(RecentResults.SelectedIndex);
        }
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e) => await OpenSelectedAsync();

    private async void OnResultDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && control.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
        {
            await OpenSelectedAsync();
        }
    }

    private void OnForgetClick(object? sender, RoutedEventArgs e)
    {
        if (_openRequest is null && RecentResults.SelectedItem is RecentWorkspaceRow row)
        {
            _ownerModel.ForgetWorkspacePath(row.Entry);
            RecentQuery.Focus();
        }
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        if (_openRequest is not null) return;
        _ownerModel.ClearRecentWorkspace();
        RecentQuery.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private async Task OpenSelectedAsync()
    {
        if (_closed || _openRequest is not null || RecentResults.SelectedItem is not RecentWorkspaceRow row) return;
        using var request = new CancellationTokenSource();
        _openRequest = request;
        UpdateActions();
        RecentStatus.Text = $"Opening {row.Name}...";
        try
        {
            var opened = await _ownerModel.OpenRecentWorkspacePathAsync(row.Entry, request.Token);
            if (_closed) return;
            if (opened) Close(true);
            else RecentStatus.Text = _ownerModel.StatusText;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            _openRequest = null;
            if (!_closed) UpdateActions();
        }
    }
}

public sealed record RecentWorkspaceRow(RecentWorkspacePath Entry)
{
    public string Path => Entry.Path;
    public string Name => System.IO.Path.GetFileName(Entry.Path) is { Length: > 0 } name ? name : Entry.Path;
    public string Kind => Entry.IsFolder ? "FOLDER" : "FILE";
}
