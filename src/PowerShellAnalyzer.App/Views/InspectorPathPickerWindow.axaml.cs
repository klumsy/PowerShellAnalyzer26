using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorPathPickerWindow : Window
{
    private const int VisibleLimit = 120;
    private readonly IReadOnlyList<InspectorPathChoice> _paths;
    private int _matchCount;

    public InspectorPathPickerWindow() : this([], null, string.Empty) { }

    internal InspectorPathPickerWindow(IReadOnlyList<InspectorPathChoice> paths, string? initialPath, string source)
    {
        _paths = paths;
        InitializeComponent();
        InspectorPathSource.Text = source;
        ApplyQuery(initialPath);
        Opened += (_, _) => InspectorPathQuery.Focus();
        AddHandler(KeyDownEvent, OnPickerKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnQueryChanged(object? sender, TextChangedEventArgs e)
    {
        if (InspectorPathChoices is not null) ApplyQuery();
    }

    private void ApplyQuery(string? initialPath = null)
    {
        var query = InspectorPathQuery.Text?.Trim() ?? string.Empty;
        var matches = query.Length == 0 ? _paths :
            _paths.Where(path => path.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        _matchCount = matches.Count;
        var exact = matches.FirstOrDefault(path => path.Path == (initialPath ?? query));
        var visible = matches.Count <= VisibleLimit ? matches :
            (exact is not null ? matches.Prepend(exact).Distinct() : matches).Take(VisibleLimit).ToArray();
        InspectorPathChoices.ItemsSource = visible;
        InspectorPathChoices.SelectedItem = exact ?? visible.FirstOrDefault();
        if (InspectorPathChoices.SelectedItem is { } selected) InspectorPathChoices.ScrollIntoView(selected);
        UpdateStatus();
    }

    private void OnPathSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateStatus();

    private void UpdateStatus()
    {
        if (InspectorPathAccept is null || InspectorPathStatus is null) return;
        var selected = InspectorPathChoices.SelectedItem as InspectorPathChoice;
        InspectorPathAccept.IsEnabled = selected is not null;
        InspectorPathAccept.Content = selected?.HiddenByFilter == true ? "Clear Filter and Go" : "Go to Path";
        InspectorPathStatus.Text = selected?.HiddenByFilter == true ? "This path is hidden by the Properties filter." :
            _matchCount == 0 ? "No matching captured paths. Unloaded pages are not searched." :
            _matchCount > VisibleLimit ? $"Showing {VisibleLimit} of {_matchCount:N0} paths; type more to narrow." :
            $"{_matchCount:N0} {(_matchCount == 1 ? "path" : "paths")} in this capture";
    }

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
        else if (InspectorPathQuery.IsFocused && e.Key is Key.Down or Key.Up && InspectorPathChoices.ItemCount > 0)
        {
            e.Handled = true;
            InspectorPathChoices.SelectedIndex = Math.Clamp(InspectorPathChoices.SelectedIndex + (e.Key == Key.Down ? 1 : -1),
                0, InspectorPathChoices.ItemCount - 1);
            if (InspectorPathChoices.SelectedItem is { } selected) InspectorPathChoices.ScrollIntoView(selected);
        }
    }

    private void OnPathDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && control.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } row &&
            row.DataContext is InspectorPathChoice choice && ReferenceEquals(choice, InspectorPathChoices.SelectedItem))
            Accept();
    }

    private void OnAcceptClick(object? sender, RoutedEventArgs e) => Accept();
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void Accept()
    {
        if (IsVisible && InspectorPathChoices.SelectedItem is InspectorPathChoice choice) Close(choice);
    }
}

public sealed record InspectorPathChoice(string Path, string Type, bool HiddenByFilter);
