using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkspaceTextSearchWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private long _interactionRevision;

    public WorkspaceTextSearchWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, _) => _interactionRevision++, RoutingStrategies.Bubble, handledEventsToo: true);
        Deactivated += (_, _) => _interactionRevision++;
        Opened += (_, _) => WorkspaceSearchQuery.Focus();
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
    }

    private async void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        // A later key can move the caret or selection without changing focus or query text.
        _interactionRevision++;
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || DataContext is not WorkspaceTextSearchViewModel viewModel) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        var inFiles = WorkspaceSearchFiles.IsFocused;
        if (!inFiles && !WorkspaceSearchQuery.IsKeyboardFocusWithin && !WorkspaceSearchResults.IsKeyboardFocusWithin) return;
        if (e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            if (WorkspaceSearchResults.ItemCount > 0)
            {
                var delta = e.Key == Key.Down ? 1 : -1;
                var index = Math.Clamp(WorkspaceSearchResults.SelectedIndex + delta, 0, WorkspaceSearchResults.ItemCount - 1);
                WorkspaceSearchResults.SelectedIndex = index;
                WorkspaceSearchResults.ScrollIntoView(index);
            }
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (!inFiles && viewModel.HasSearched && viewModel.CanOpen)
            {
                await OpenSelectionAsync();
            }
            else if (inFiles || WorkspaceSearchQuery.IsKeyboardFocusWithin)
            {
                await viewModel.SearchAsync(_lifetime.Token);
            }
        }
    }

    private void OnClearFilePatternsClick(object? sender, RoutedEventArgs e)
    {
        WorkspaceSearchFiles.Focus(NavigationMethod.Tab);
        WorkspaceSearchFiles.Clear();
    }

    private async void OnSearchClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is WorkspaceTextSearchViewModel viewModel) await viewModel.SearchAsync(_lifetime.Token);
    }

    private async void OnResultDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && (control as ListBoxItem ?? control.FindAncestorOfType<ListBoxItem>()) is
            { DataContext: WorkspaceTextMatch match } && DataContext is WorkspaceTextSearchViewModel viewModel &&
            viewModel.ContainsExactMatch(match))
        {
            viewModel.SelectedMatch = match;
            await OpenSelectionAsync();
        }
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e) => await OpenSelectionAsync();

    private void OnPrepareReplacementClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is WorkspaceTextSearchViewModel viewModel && viewModel.PrepareReplacement() is { } seed) Close(seed);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async Task OpenSelectionAsync()
    {
        if (DataContext is WorkspaceTextSearchViewModel viewModel)
        {
            var token = _lifetime.Token;
            var origin = FocusManager?.GetFocusedElement();
            var revision = _interactionRevision;
            var request = viewModel.OpenSelectedAsync(token);
            if (ReferenceEquals(origin, WorkspaceSearchOpenButton) && !WorkspaceSearchOpenButton.IsEnabled)
            {
                // Disablement can move the button's focus synchronously, before input can interleave.
                origin = FocusManager?.GetFocusedElement();
                revision = _interactionRevision;
            }
            var action = await request;
            if (token.IsCancellationRequested) return;
            if (action?.Activation is not null || !viewModel.IsCurrent)
            {
                Close(action?.Activation);
            }
            else if (action?.Preview is { } preview && ReferenceEquals(viewModel.Preview, preview))
            {
                WorkspaceSearchPreview.CaretIndex = preview.MatchStart + preview.MatchLength;
                WorkspaceSearchPreview.SelectionStart = preview.MatchStart;
                WorkspaceSearchPreview.SelectionEnd = preview.MatchStart + preview.MatchLength;
                // A completed read may publish without reclaiming focus from a newer interaction.
                if (revision == _interactionRevision && ReferenceEquals(origin, FocusManager?.GetFocusedElement()))
                    WorkspaceSearchPreview.Focus();
            }
        }
    }
}
