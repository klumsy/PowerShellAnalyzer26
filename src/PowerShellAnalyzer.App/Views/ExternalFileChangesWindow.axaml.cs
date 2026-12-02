using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class ExternalFileChangesWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<DocumentTabViewModel> _observed = new();
    private readonly MainWindowViewModel? _owner;
    private bool _checking;

    public ExternalFileChangesWindow()
    {
        InitializeComponent();
        Opened += async (_, _) =>
        {
            if (_owner is not { } owner) return;
            owner.Documents.CollectionChanged += OnOpenDocumentsChanged;
            SyncSubscriptions(owner);
            await CheckAsync();
        };
        Closed += (_, _) =>
        {
            if (_owner is { } owner) owner.Documents.CollectionChanged -= OnOpenDocumentsChanged;
            foreach (var tab in _observed) tab.PropertyChanged -= OnDiskStateChanged;
            _observed.Clear();
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
        AddHandler(KeyDownEvent, OnChangesKeyDown, RoutingStrategies.Tunnel);
    }

    internal ExternalFileChangesWindow(MainWindowViewModel owner) : this() => _owner = owner;

    private async Task CheckAsync()
    {
        if (_checking || _owner is not { } owner) return;
        var token = _lifetime.Token;
        _checking = true;
        ExternalDiskHeadline.Text = "Checking open files...";
        RefreshExternalDisks.IsEnabled = OpenExternalDiskTab.IsEnabled = false;
        CloseExternalDisks.Focus();
        try
        {
            await owner.CheckOpenDocumentDiskStatesAsync(token);
            if (token.IsCancellationRequested) return;
            UpdateRows(owner);
            if (ExternalDiskList.SelectedIndex >= 0) ExternalDiskList.Focus();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            _checking = false;
            if (!token.IsCancellationRequested)
            {
                RefreshExternalDisks.IsEnabled = true;
                OpenExternalDiskTab.IsEnabled = ExternalDiskList.SelectedIndex >= 0;
            }
        }
    }

    private void OnOpenDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_owner is not { } owner) return;
        SyncSubscriptions(owner);
        if (!_checking) UpdateRows(owner);
    }

    private void SyncSubscriptions(MainWindowViewModel owner)
    {
        foreach (var removed in _observed.Where(tab => !owner.Documents.Contains(tab)).ToArray())
        {
            removed.PropertyChanged -= OnDiskStateChanged;
            _observed.Remove(removed);
        }
        foreach (var tab in owner.Documents)
            if (_observed.Add(tab)) tab.PropertyChanged += OnDiskStateChanged;
    }

    private void OnDiskStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_checking && e.PropertyName == nameof(DocumentTabViewModel.DiskState) && _owner is { } owner)
            UpdateRows(owner);
    }

    private void UpdateRows(MainWindowViewModel owner)
    {
        var previous = ExternalDiskList.SelectedItem as DocumentTabViewModel;
        var rows = owner.Documents.Where(document => document.HasExternalDiskState).ToArray();
        if (!ExternalDiskList.Items.Cast<DocumentTabViewModel>().SequenceEqual(rows))
        {
            ExternalDiskList.ItemsSource = rows;
            ExternalDiskList.SelectedIndex = rows.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(rows, previous));
        }
        ExternalDiskHeadline.Text = rows.Length switch
        {
            0 => "No external changes detected",
            1 => "1 open file needs review",
            _ => $"{rows.Length:N0} open files need review"
        };
    }

    private void OpenTab()
    {
        if (!_checking && ExternalDiskList.SelectedItem is DocumentTabViewModel tab && _owner?.Documents.Contains(tab) == true)
            Close(tab);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        OpenExternalDiskTab.IsEnabled = !_checking && ExternalDiskList.SelectedIndex >= 0;

    private void OnChangesKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && ExternalDiskList.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            OpenTab();
        }
    }

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source &&
            (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { } item &&
            ReferenceEquals(item.FindAncestorOfType<ListBox>(), ExternalDiskList))
            OpenTab();
    }

    private async void OnRefreshClick(object? sender, RoutedEventArgs e) => await CheckAsync();
    private void OnOpenClick(object? sender, RoutedEventArgs e) => OpenTab();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
