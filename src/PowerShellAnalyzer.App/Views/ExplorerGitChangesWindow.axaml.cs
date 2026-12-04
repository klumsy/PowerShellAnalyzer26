using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ExplorerGitChangesWindow : Window
{
    private MainWindowViewModel? _owner;
    private ExplorerGitChangesViewModel? _changes;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _revealing;

    public ExplorerGitChangesWindow()
    {
        InitializeComponent();
        Opened += (_, _) => GitChangesQuery.Focus();
        Closed += (_, _) =>
        {
            if (_owner is not null) _owner.PropertyChanged -= OnOwnerChanged;
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
        AddHandler(KeyDownEvent, OnChangesKeyDown, RoutingStrategies.Tunnel);
    }

    internal ExplorerGitChangesWindow(MainWindowViewModel owner) : this()
    {
        _owner = owner;
        DataContext = _changes = new(owner.WorkspaceFolderPath, owner.CanCompareExplorerFiles);
        _changes.Publish(owner.ExplorerGitStatus, owner.ExplorerGitMessage);
        owner.PropertyChanged += OnOwnerChanged;
    }

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_owner is not { } owner || _changes is not { } changes) return;
        if (!owner.ExplorerGitEnabled || owner.WorkspaceFolderPath != changes.Folder)
        {
            Close();
            return;
        }
        if (e.PropertyName is nameof(MainWindowViewModel.ExplorerGitStatus) or nameof(MainWindowViewModel.ExplorerGitMessage))
            changes.Publish(owner.ExplorerGitStatus, owner.ExplorerGitMessage);
    }

    private async void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        if (_owner is not { } owner) return;
        GitChangesNotice.Text = "Read-only review";
        GitChangesRefresh.IsEnabled = false;
        try { await owner.RefreshExplorerGitAsync(); }
        finally { if (IsVisible) GitChangesRefresh.IsEnabled = true; }
    }

    private async void OnRevealClick(object? sender, RoutedEventArgs e)
    {
        if (_revealing || _owner is not { } owner || _changes?.CanReveal != true || CaptureSelection() is not { } target) return;
        _revealing = true;
        var token = _lifetime.Token;
        try
        {
            if (await owner.RevealExplorerGitChangeAsync(target.Snapshot, target.Entry, target.IsCurrent,
                message => GitChangesNotice.Text = message, token) && Owner is MainWindow parent)
            {
                Close();
                Dispatcher.UIThread.Post(() =>
                {
                    if (parent.IsVisible && ReferenceEquals(parent.DataContext, owner))
                        parent.WorkbenchSidebar.FocusExplorer(owner);
                }, DispatcherPriority.Loaded);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { _revealing = false; }
    }

    private async void OnCompareClick(object? sender, RoutedEventArgs e) => await CompareAsync();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnChangeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control source && (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { } row &&
            ReferenceEquals(row.DataContext, GitChangesList.SelectedItem))
            await CompareAsync();
    }

    private async Task CompareAsync()
    {
        if (_changes?.CanCompare != true || _owner is not { } owner || CaptureSelection() is not { } target) return;
        using var comparison = owner.CaptureGitChangeComparison(target.Snapshot, target.Entry, target.IsCurrent);
        if (comparison is null)
        {
            GitChangesNotice.Text = "The selection is no longer available. Refresh Git and try again.";
            return;
        }
        var focused = FocusManager?.GetFocusedElement();
        var dialog = new DocumentDiskComparisonWindow { DataContext = comparison };
        await dialog.ShowDialog<bool>(this);
        if (IsVisible && focused is Control { IsEffectivelyVisible: true } control)
            control.Focus();
    }

    private (WorkspaceGitStatus Snapshot, WorkspaceGitEntry Entry, Func<bool> IsCurrent)? CaptureSelection()
    {
        if (!IsVisible || _changes is not { Snapshot: { } snapshot, Selected: { } entry } changes) return null;
        return (snapshot, entry, () => IsVisible && ReferenceEquals(changes.Snapshot, snapshot) &&
            ReferenceEquals(changes.Selected, entry));
    }

    private async void OnChangesKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && (GitChangesQuery.IsKeyboardFocusWithin || GitChangesList.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            await CompareAsync();
        }
        else if (GitChangesQuery.IsKeyboardFocusWithin && e.Key is Key.Up or Key.Down && GitChangesList.ItemCount > 0)
        {
            e.Handled = true;
            GitChangesList.SelectedIndex = Math.Clamp(GitChangesList.SelectedIndex + (e.Key == Key.Down ? 1 : -1),
                0, GitChangesList.ItemCount - 1);
            GitChangesList.ScrollIntoView(GitChangesList.SelectedIndex);
        }
    }
}
