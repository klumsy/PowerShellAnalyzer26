using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorObjectPickerWindow : Window
{
    private readonly InspectorObjectChoice[] _captures;
    private readonly InspectorTargetViewModel? _initial;
    private CancellationTokenSource? _search;
    private string? _matchedQuery;

    public InspectorObjectPickerWindow() : this([], null, string.Empty) { }

    internal InspectorObjectPickerWindow(InspectorObjectChoice[] captures, InspectorTargetViewModel? initial, string runspace)
    {
        _captures = captures;
        _initial = initial;
        InitializeComponent();
        InspectorObjectRunspace.Text = $"{runspace} / Captured when opened";
        AddHandler(KeyDownEvent, OnPickerKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) =>
        {
            InspectorObjectQuery.Focus();
            ApplyMatches(_captures, string.Empty, _initial);
        };
        Closed += (_, _) =>
        {
            _search?.Cancel();
            _search = null;
        };
    }

    private async void OnQueryChanged(object? sender, TextChangedEventArgs e)
    {
        if (!IsVisible) return;
        var query = InspectorObjectQuery.Text ?? string.Empty;
        if (_search is null && _matchedQuery == query) return;
        var previous = (InspectorObjectMatches.SelectedItem as InspectorObjectChoice)?.Target;
        _search?.Cancel();
        using var request = new CancellationTokenSource();
        _search = request;
        InspectorObjectAccept.IsEnabled = false;
        InspectorObjectStatus.Text = "Searching captured objects...";
        try
        {
            await Task.Delay(55, request.Token);
            var matches = await Task.Run(() => InspectorObjectChoice.Filter(_captures, query, request.Token), request.Token);
            if (IsVisible && ReferenceEquals(request, _search) && !request.IsCancellationRequested)
            {
                _search = null;
                ApplyMatches(matches, query, previous);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
    }

    private void ApplyMatches(InspectorObjectChoice[] matches, string query, InspectorTargetViewModel? previous)
    {
        _matchedQuery = query;
        InspectorObjectMatches.ItemsSource = matches;
        InspectorObjectMatches.SelectedItem = matches.FirstOrDefault(row => ReferenceEquals(row.Target, previous)) ?? matches.FirstOrDefault();
        if (InspectorObjectMatches.SelectedItem is { } selected) InspectorObjectMatches.ScrollIntoView(selected);
        InspectorObjectEmpty.IsVisible = matches.Length == 0;
        InspectorObjectStatus.Text = $"{matches.Length:N0} of {_captures.Length:N0} objects";
        UpdateAccept();
    }

    private bool CanAccept() => IsVisible && _search is null && _matchedQuery == (InspectorObjectQuery.Text ?? string.Empty) &&
        InspectorObjectMatches.SelectedItem is InspectorObjectChoice;

    private void UpdateAccept() => InspectorObjectAccept.IsEnabled = CanAccept();

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateAccept();

    private void OnPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(null);
        }
        else if (e.Key == Key.Enter && e.Source is not Button)
        {
            e.Handled = true;
            Accept();
        }
        else if (InspectorObjectQuery.IsKeyboardFocusWithin && e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown &&
            _search is null && InspectorObjectMatches.ItemCount > 0)
        {
            e.Handled = true;
            var page = Math.Max(1, (int)(InspectorObjectMatches.Bounds.Height / 36) - 1);
            var delta = e.Key switch { Key.Up => -1, Key.PageUp => -page, Key.PageDown => page, _ => 1 };
            InspectorObjectMatches.SelectedIndex = Math.Clamp(InspectorObjectMatches.SelectedIndex + delta, 0, InspectorObjectMatches.ItemCount - 1);
            InspectorObjectMatches.ScrollIntoView(InspectorObjectMatches.SelectedIndex);
        }
    }

    private void OnObjectDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control origin && origin.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } row &&
            row.DataContext is InspectorObjectChoice && ReferenceEquals(row.DataContext, InspectorObjectMatches.SelectedItem))
            Accept();
    }

    private void OnAcceptClick(object? sender, RoutedEventArgs e) => Accept();
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void Accept()
    {
        if (CanAccept() && InspectorObjectMatches.SelectedItem is InspectorObjectChoice choice) Close(choice);
    }
}
