using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkspaceReferencesWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private WorkspaceReferences? _result;
    private bool _navigating;

    internal MainWindowViewModel.ReferenceLookup? Search { get; init; }

    public WorkspaceReferencesWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
        AddHandler(KeyDownEvent, OnReferenceKeyDown, RoutingStrategies.Tunnel);
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        CloseReferenceButton.Focus();
        if (Search is not { } search)
            return;
        if (search.IsFileLookup)
        {
            Title = "Find File References";
            ReferenceHeading.Text = "Finding file references...";
            ReferenceScope.Text = "Matches literal paths and path variables assigned immediately before use. Module names, dynamic paths, and working-location-relative calls are not resolved.";
            AutomationProperties.SetName(ReferenceList, "PowerShell file references");
        }
        var token = _lifetime.Token;
        try
        {
            _result = await search.Build(token);
            if (token.IsCancellationRequested)
                return;
            if (_result is not { } result)
            {
                ReferenceHeading.Text = search.IsFileLookup ? "File references unavailable" : "No verified declaration";
                ReferenceStatus.Text = search.IsFileLookup ? "The file, workspace, or a draft changed. Reopen Find File References."
                    : "Try a source-local variable, a function or filter name, or a named argument or splat key in an idle runspace.";
                return;
            }
            var calls = result.Entries.Count - 1;
            if (search.IsFileLookup)
            {
                var count = result.Entries.Count;
                ReferenceHeading.Text = $"{result.Name}  |  {count:N0} {(count == 1 ? "reference" : "references")}";
                ReferenceStatus.Text = result.LimitReached || result.SkippedSources > 0
                    ? "Partial results: some sources were unreadable, unsupported, or outside scan limits."
                    : "Searched open drafts and workspace files without running or loading PowerShell source.";
            }
            else if (result.IsSourceVariable)
            {
                ReferenceHeading.Text = $"{result.Name}  |  {result.Entries.Count} local {(result.Entries.Count == 1 ? "site" : "sites")}";
                ReferenceScope.Text = "Source-local parameters, assignments, reads and splats. The definition target is first.";
                ReferenceStatus.Text = result.OmittedVariableSites > 0
                    ? $"{result.OmittedVariableSites} same-name site(s) outside this local binding were not included."
                    : "Searched this script or function scope without running PowerShell commands.";
            }
            else if (result.IsSourceType)
            {
                ReferenceHeading.Text = $"{result.Name}  |  {calls} verified {(calls == 1 ? "reference" : "references")}";
                ReferenceScope.Text = "PowerShell type and member references with verified source bindings. The declaration is first.";
                ReferenceStatus.Text = result.LimitReached || result.SkippedSources > 0
                    ? "Partial results: some sources were unreadable, unsupported, or outside scan limits."
                    : result.UnresolvedTypeSites > 0 ? $"{result.UnresolvedTypeSites:N0} same-name site(s) could not be linked."
                    : "Searched open drafts and workspace files without loading modules or executing source.";
            }
            else if (result.IsSourceParameter)
            {
                ReferenceHeading.Text = $"{result.Name}  |  {calls} verified {(calls == 1 ? "argument site" : "argument sites")}";
                ReferenceScope.Text = "Explicit arguments and verified splat keys for this parameter, including declared aliases. Abbreviations, positional arguments and dynamic calls are excluded.";
                ReferenceStatus.Text = result.LimitReached || result.SkippedSources > 0
                    ? "Partial results: some sources were unreadable, unsupported, or outside scan limits."
                    : "Searched open PowerShell drafts and available workspace scripts.";
            }
            else
            {
                ReferenceHeading.Text = $"{result.Name}  |  {calls} verified {(calls == 1 ? "call" : "calls")}";
                if (result.IsModuleExport)
                    ReferenceScope.Text = "Verified workspace imports, including prefixed calls and exported aliases. No module was loaded.";
                ReferenceStatus.Text = result.LimitReached || result.SkippedSources > 0
                    ? "Partial results: some sources were unreadable, unsupported, or outside scan limits."
                    : result.UnresolvedCalls > 0 ? $"{result.UnresolvedCalls:N0} same-name call(s) could not be linked."
                    : "Searched open PowerShell drafts and available workspace scripts.";
            }
            ReferenceList.ItemsSource = result.Entries;
            if (result.Entries.Count > 0)
            {
                ReferenceList.SelectedIndex = !search.IsFileLookup && calls > 0 ? 1 : 0;
                ReferenceList.Focus();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void OnReferenceSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        OpenReferenceButton.IsEnabled = !_navigating && ReferenceList.SelectedItem is WorkspaceReference;

    private async void OnReferenceKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && ReferenceList.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            await OpenReferenceAsync(ReferenceList.SelectedItem);
        }
    }

    private async void OnReferenceDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { } row &&
            ReferenceEquals(row.FindAncestorOfType<ListBox>(), ReferenceList))
            await OpenReferenceAsync(row.DataContext);
    }

    private async void OnOpenReferenceClick(object? sender, RoutedEventArgs e) => await OpenReferenceAsync(ReferenceList.SelectedItem);
    private void OnCloseReferenceClick(object? sender, RoutedEventArgs e) => Close();

    private async Task OpenReferenceAsync(object? item)
    {
        if (_navigating || Search is not { } search || _result is not { } result || item is not WorkspaceReference row)
            return;
        var token = _lifetime.Token;
        _navigating = true;
        OpenReferenceButton.IsEnabled = false;
        try
        {
            var target = await search.Open(result, row, token);
            if (token.IsCancellationRequested)
                return;
            if (target is not null)
                Close(new ReferenceJump(target, row.Length));
            else
                ReferenceStatus.Text = search.IsFileLookup ? "The source or target file changed. Close and run Find File References again."
                    : "The source or runspace changed. Close and run Find References again.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            _navigating = false;
            if (!token.IsCancellationRequested)
                OpenReferenceButton.IsEnabled = ReferenceList.SelectedItem is WorkspaceReference;
        }
    }

    internal sealed record ReferenceJump(WorkspaceSymbolNavigation Target, int Length);
}
