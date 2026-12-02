using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkspaceCallHierarchyWindow : Window
{
    private const int MaximumHistory = 24;
    private readonly Stack<(WorkspaceCallHierarchy Graph, int Direction, int Group, int Site)> _history = new();
    private readonly CancellationTokenSource _lifetime = new();
    private WorkspaceCallHierarchy? _current;
    private bool _busy;

    internal MainWindowViewModel.ReferenceSearch? Search { get; init; }

    public WorkspaceCallHierarchyWindow()
    {
        InitializeComponent();
        Opened += async (_, _) => await ExploreAsync(null);
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
        AddHandler(KeyDownEvent, OnCallKeyDown, RoutingStrategies.Tunnel);
    }

    private async Task ExploreAsync(WorkspaceCallGroup? group)
    {
        if (_busy || Search is not { } search) return;
        var prior = _current;
        if (group is not null && (prior is null || group.Declaration is null)) return;
        var token = _lifetime.Token;
        _busy = true;
        EnableActions();
        CloseCalls.Focus();
        CallStatus.Text = "Scanning the workspace without running source.";
        try
        {
            var result = await search.BuildHierarchy(prior, group, token);
            if (token.IsCancellationRequested) return;
            if (result is null)
            {
                if (prior is null)
                {
                    CallHeading.Text = "No verified declaration";
                    CallStatus.Text = "Place the caret on a source function, filter, or a supported literal call.";
                }
                else
                    CallStatus.Text = "That source or runspace changed. Close and reopen Call Hierarchy.";
                return;
            }

            if (prior is not null)
                _history.Push((prior, CallDirection.SelectedIndex, CallGroups.SelectedIndex, CallSites.SelectedIndex));
            ShowGraph(result, CallDirection.SelectedIndex, 0, 0);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            _busy = false;
            if (!token.IsCancellationRequested)
            {
                EnableActions();
                if (CallGroups.ItemCount > 0) CallGroups.Focus();
                else if (CallDirection.IsEnabled) CallDirection.Focus();
            }
        }
    }

    private void ShowGraph(WorkspaceCallHierarchy graph, int direction, int group, int site)
    {
        _current = graph;
        CallHeading.Text = graph.Name;
        CallLocation.Text = graph.IsCandidateAnchor
            ? $"{graph.Declaration.HierarchyLocation} | Source candidate" : graph.Declaration.HierarchyLocation;
        ToolTip.SetTip(CallLocation, graph.Declaration.Location);
        CallerDirection.Content = $"Callers ({graph.Callers.Count})";
        CalleeDirection.Content = $"Callees ({graph.Callees.Count})";
        CallDirection.SelectedIndex = direction;
        ShowDirection(group, site);
    }

    private void ShowDirection(int group = 0, int site = 0)
    {
        if (_current is not { } graph) return;
        var incoming = CallDirection.SelectedIndex == 0;
        var groups = incoming ? graph.Callers : graph.Callees;
        CallGroups.ItemsSource = groups;
        CallGroups.SelectedIndex = groups.Count == 0 ? -1 : Math.Clamp(group, 0, groups.Count - 1);
        ShowSites(site);

        CallGroupHeading.Text = incoming ? "Callers" : "Callees";
        if (groups.Count == 0) CallGroupHeading.Text += "  |  None found";
        var unresolved = incoming ? graph.UnboundIncoming : graph.UnboundOutgoing;
        CallStatus.Text = string.Join(" ", new[]
        {
            graph.IsCandidateAnchor || groups.Any(group => group.Sites.Any(site => site.IsSourceCandidate))
                ? "Source candidates are not runtime bindings." : "Verified literal calls only.",
            unresolved == 0 ? null : $"{unresolved} outside the graph or unresolved.",
            graph.LimitReached || graph.SkippedSources > 0 ? "Partial scan: some sources or calls were skipped." : null
        }.OfType<string>());
        EnableActions();
    }

    private void ShowSites(int site = 0)
    {
        var sites = (CallGroups.SelectedItem as WorkspaceCallGroup)?.Sites;
        CallSites.ItemsSource = sites;
        CallSites.SelectedIndex = sites is { Count: > 0 } ? Math.Clamp(site, 0, sites.Count - 1) : -1;
        CallSiteHeading.Text = sites is null ? "Call sites" : $"Call sites  |  {sites.Count}";
        EnableActions();
    }

    private void EnableActions()
    {
        CallGroups.IsEnabled = CallSites.IsEnabled = CallDirection.IsEnabled = !_busy && _current is not null;
        CallDefinition.IsEnabled = !_busy && _current is not null;
        CallBack.IsEnabled = !_busy && _history.Count > 0;
        ExploreCall.IsEnabled = !_busy && _history.Count < MaximumHistory &&
            CallGroups.SelectedItem is WorkspaceCallGroup { Declaration: not null };
        OpenCallSite.IsEnabled = !_busy && CallSites.SelectedItem is WorkspaceReference;
    }

    private async Task OpenAsync(WorkspaceReference? row)
    {
        if (_busy || Search is not { } search || _current is not { } graph || row is null) return;
        var token = _lifetime.Token;
        _busy = true;
        EnableActions();
        try
        {
            var navigation = await search.OpenHierarchy(graph, row, token);
            if (token.IsCancellationRequested) return;
            if (navigation is not null)
                Close(new WorkspaceReferencesWindow.ReferenceJump(navigation, row.Length));
            else
                CallStatus.Text = "That source or runspace changed. Close and reopen Call Hierarchy.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            _busy = false;
            if (!token.IsCancellationRequested) EnableActions();
        }
    }

    private void GoBack()
    {
        if (_busy || !_history.TryPop(out var item)) return;
        ShowGraph(item.Graph, item.Direction, item.Group, item.Site);
        CallGroups.Focus();
    }

    private Task ExploreSelectedAsync()
    {
        if (ExploreCall.IsEnabled && CallGroups.SelectedItem is WorkspaceCallGroup group) return ExploreAsync(group);
        if (CallSites.ItemCount > 0) CallSites.Focus();
        return Task.CompletedTask;
    }

    private void OnDirectionChanged(object? sender, SelectionChangedEventArgs e) => ShowDirection();
    private void OnGroupChanged(object? sender, SelectionChangedEventArgs e) => ShowSites();
    private void OnSiteChanged(object? sender, SelectionChangedEventArgs e) => EnableActions();
    private void OnBackClick(object? sender, RoutedEventArgs e) => GoBack();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    private async void OnExploreClick(object? sender, RoutedEventArgs e) => await ExploreSelectedAsync();
    private async void OnOpenSiteClick(object? sender, RoutedEventArgs e) => await OpenAsync(CallSites.SelectedItem as WorkspaceReference);
    private async void OnDefinitionClick(object? sender, RoutedEventArgs e) => await OpenAsync(_current?.Declaration);

    private async void OnGroupDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (IsInItem(e.Source, CallGroups)) await ExploreSelectedAsync();
    }

    private async void OnSiteDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (IsInItem(e.Source, CallSites)) await OpenAsync(CallSites.SelectedItem as WorkspaceReference);
    }

    private static bool IsInItem(object? source, ListBox list) =>
        source is Avalonia.Visual visual &&
        (visual as ListBoxItem ?? visual.FindAncestorOfType<ListBoxItem>()) is { } row &&
        ReferenceEquals(row.FindAncestorOfType<ListBox>(), list);

    private async void OnCallKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt && CallBack.IsEnabled)
        {
            e.Handled = true;
            GoBack();
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            if (CallGroups.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                await ExploreSelectedAsync();
            }
            else if (CallSites.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                await OpenAsync(CallSites.SelectedItem as WorkspaceReference);
            }
        }
    }
}
