using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class HostPromptCard
{
    private readonly ConditionalWeakTable<HostPromptRequest, ChoiceSearchDraft> _choiceSearchDrafts = new();
    private ChoiceSearchDraft? _choiceSearchDraft;
    private HostChoiceSearchRow[] _choiceSearchMatches = [];

    private static bool UsesSearchableChoices(HostPromptRequest? prompt) =>
        prompt is { Kind: HostPromptKind.Choice or HostPromptKind.MultipleChoice, Choices.Count: > 32 };

    internal void SetChoiceSearchSurfaceHeight(double availableHeight)
    {
        if (availableHeight <= 0) return;
        // Keep the prompt actions and at least part of the transcript in a shallow runspace pane.
        HostChoiceSearchResults.Height = Math.Clamp(availableHeight - 210, 44, 96);
    }

    private void SetSearchableChoices(HostPromptRequest? prompt)
    {
        _choiceSearchDraft = null;
        _choiceSearchMatches = [];
        HostChoiceSearchResults.ItemsSource = null;
        HostChoiceSearch.IsVisible = prompt is not null;
        HostChoiceSearchStatus.IsVisible = prompt is not null;
        HostMultipleChoiceCount.IsVisible = prompt is null;
        Grid.SetColumnSpan(PromptTitle, prompt is null ? 2 : 1);
        HostChoiceSearchEmpty.IsVisible = false;
        HostMultipleChoiceDefaults.IsVisible = _shown?.Kind == HostPromptKind.MultipleChoice;
        if (prompt is null)
        {
            HostChoiceSearchQuery.Text = string.Empty;
            return;
        }

        var draft = _choiceSearchDrafts.GetValue(prompt, static p => new(p));
        _choiceSearchDraft = draft;
        HostMultipleChoiceActions.IsVisible = true;
        HostChoiceSearchQuery.Text = draft.Query;
        RefreshChoiceSearch();
    }

    private void OnChoiceSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (_choiceSearchDraft is not { } draft || draft.Query == HostChoiceSearchQuery.Text) return;
        draft.Query = HostChoiceSearchQuery.Text ?? string.Empty;
        RefreshChoiceSearch();
    }

    private void RefreshChoiceSearch()
    {
        if (_choiceSearchDraft is not { } draft) return;
        var query = draft.Query.Trim();
        var cursor = HostChoiceSearchResults.SelectedItem;
        _choiceSearchMatches = query.Length == 0 ? draft.Rows : draft.Rows.Where(row =>
            row.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Help.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        HostChoiceSearchResults.ItemsSource = _choiceSearchMatches;
        HostChoiceSearchEmpty.IsVisible = _choiceSearchMatches.Length == 0;
        if (cursor is HostChoiceSearchRow active && _choiceSearchMatches.Contains(active)) HostChoiceSearchResults.SelectedItem = active;
        UpdateChoiceSearchActions();
    }

    private bool NavigateChoiceSearch(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return false;
        if (HostChoiceSearchQuery.IsFocused && e.Key == Key.Down)
        {
            FocusChoiceSearchMatch();
        }
        else if (HostChoiceSearchQuery.IsFocused && e.Key == Key.Escape && !string.IsNullOrEmpty(HostChoiceSearchQuery.Text))
        {
            HostChoiceSearchQuery.Clear();
        }
        else if (HostChoiceSearchResults.IsKeyboardFocusWithin && e.Key == Key.Space &&
            HostChoiceSearchResults.SelectedItem is HostChoiceSearchRow row)
        {
            PickChoiceSearchRow(row, toggle: true);
        }
        else return false;
        e.Handled = true;
        return true;
    }

    private bool HandleChoiceSearchEnter()
    {
        if (HostChoiceSearchQuery.IsFocused)
        {
            FocusChoiceSearchMatch();
            return true;
        }
        if (!HostChoiceSearchResults.IsKeyboardFocusWithin ||
            HostChoiceSearchResults.SelectedItem is not HostChoiceSearchRow row) return false;
        if (_shown?.Kind == HostPromptKind.Choice) PickChoiceSearchRow(row, toggle: false);
        HostPromptSend.Focus();
        return true;
    }

    private void FocusChoiceSearchMatch()
    {
        if (_choiceSearchDraft is not { } draft ||
            (HostChoiceSearchResults.SelectedItem as HostChoiceSearchRow ?? _choiceSearchMatches.FirstOrDefault()) is not { } row)
            return;
        var results = HostChoiceSearchResults;
        results.SelectedItem = row;
        results.ScrollIntoView(row);
        if (TryFocus()) return;
        results.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.Post(() =>
        {
            if (results.IsKeyboardFocusWithin) TryFocus();
        }, DispatcherPriority.Loaded);

        bool TryFocus() => ReferenceEquals(_choiceSearchDraft, draft) && ReferenceEquals(results.SelectedItem, row) &&
            results.ContainerFromItem(row)?.Focus(NavigationMethod.Directional) == true;
    }

    private void OnChoiceSearchRowClick(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: HostChoiceSearchRow row }) PickChoiceSearchRow(row, toggle: true);
    }

    private void PickChoiceSearchRow(HostChoiceSearchRow row, bool toggle)
    {
        if (_choiceSearchDraft is not { } draft || _shown is not { } prompt || _submitted ||
            !_choiceSearchMatches.Contains(row)) return;
        if (row.IsPicked && !toggle) return;
        if (prompt.Kind == HostPromptKind.Choice && draft.Picked.Count > 0 && draft.Picked[0] != row.Index)
        {
            draft.Rows[draft.Picked[0]].IsPicked = false;
            draft.Picked.Clear();
        }
        row.IsPicked = !row.IsPicked;
        if (row.IsPicked) draft.Picked.Add(row.Index);
        else draft.Picked.Remove(row.Index);
        UpdatePromptActions();
    }

    private void SetSearchableChoiceSelection(IReadOnlyList<int> picked)
    {
        if (_choiceSearchDraft is not { } draft || _submitted) return;
        HostChoiceSearchQuery.Focus();
        draft.Picked.Clear();
        draft.Picked.AddRange(picked);
        var indices = picked.ToHashSet();
        foreach (var row in draft.Rows) row.IsPicked = indices.Contains(row.Index);
        UpdatePromptActions();
    }

    private void UpdateChoiceSearchActions()
    {
        if (_shown is not { } prompt || _choiceSearchDraft is not { } draft) return;
        var count = draft.Picked.Count;
        var hidden = count - _choiceSearchMatches.Count(row => row.IsPicked);
        var filterStatus = _choiceSearchMatches.Length == 0 ? "No matches" : $"{_choiceSearchMatches.Length} of {draft.Rows.Length} shown";
        var selection = hidden > 0 ? $"{count} picked / {hidden} hidden" : $"{count} picked";
        HostChoiceSearchStatus.Text = count == 0 && prompt.DefaultChoice is { } suggested
            ? $"Suggested: {draft.Rows[suggested].Label}" : selection;
        ToolTip.SetTip(HostChoiceSearchStatus, $"{HostChoiceSearchStatus.Text} | {filterStatus}");
        HostMultipleChoiceClear.IsEnabled = !_submitted && count > 0;
        HostMultipleChoiceDefaults.IsEnabled = !_submitted && prompt.DefaultChoices.Count != 0 &&
            !prompt.DefaultChoices.SequenceEqual(draft.Picked);
    }

    private sealed class ChoiceSearchDraft
    {
        public ChoiceSearchDraft(HostPromptRequest prompt)
        {
            Picked = [.. prompt.DefaultChoices];
            var defaults = Picked.ToHashSet();
            Rows = prompt.Choices.Select(choice => new HostChoiceSearchRow(choice) { IsPicked = defaults.Contains(choice.Index) }).ToArray();
        }

        public string Query { get; set; } = string.Empty;
        public HostChoiceSearchRow[] Rows { get; }
        public List<int> Picked { get; }
    }
}
