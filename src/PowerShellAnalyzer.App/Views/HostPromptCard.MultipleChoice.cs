using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class HostPromptCard
{
    private readonly ConditionalWeakTable<HostPromptRequest, MultipleChoiceDraft> _multipleChoiceDrafts = new();
    private MultipleChoiceDraft? _multipleChoiceDraft;
    private CheckBox[] _multipleChoiceChecks = [];
    private bool _syncingMultipleChoices;

    private void SetMultipleChoices(HostPromptRequest? prompt)
    {
        HostMultipleChoiceFields.Children.Clear();
        HostMultipleChoiceScroll.IsVisible = HostMultipleChoiceActions.IsVisible = prompt is not null;
        _multipleChoiceChecks = [];
        _multipleChoiceDraft = null;
        if (prompt is null) return;

        var draft = _multipleChoiceDrafts.GetValue(prompt, static request => new(request.DefaultChoices));
        _multipleChoiceDraft = draft;
        _multipleChoiceChecks = prompt.Choices.Select(choice =>
        {
            var check = new CheckBox
            {
                MinHeight = 22,
                Padding = new Thickness(2, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsChecked = draft.Selected.Contains(choice.Index),
                Content = new TextBlock { Text = choice.Label, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            AutomationProperties.SetName(check, choice.Label);
            AutomationProperties.SetHelpText(check, choice.Help);
            ToolTip.SetTip(check, string.IsNullOrWhiteSpace(choice.Help) ? choice.Label : new TextBlock
            {
                Text = $"{choice.Label}\n{choice.Help}", TextWrapping = TextWrapping.Wrap, MaxWidth = 320
            });
            check.IsCheckedChanged += (_, _) =>
            {
                if (_syncingMultipleChoices || _submitted || !ReferenceEquals(_shown, prompt)) return;
                if (check.IsChecked == true) draft.Selected.Add(choice.Index);
                else draft.Selected.Remove(choice.Index);
                UpdateMultipleChoiceActions();
            };
            HostMultipleChoiceFields.Children.Add(check);
            return check;
        }).ToArray();
    }

    private bool NavigateMultipleChoices(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return false;
        var index = Array.FindIndex(_multipleChoiceChecks, check => check.IsFocused);
        if (index < 0) return false;
        var last = _multipleChoiceChecks.Length - 1;
        var next = e.Key switch { Key.Up => Math.Max(0, index - 1), Key.Down => Math.Min(last, index + 1), Key.Home => 0, _ => last };
        _multipleChoiceChecks[next].Focus(NavigationMethod.Directional);
        e.Handled = true;
        return true;
    }

    private void OnMultipleChoiceDefaults(object? sender, RoutedEventArgs e) =>
        SetChoiceDefaultsOrClear(_shown?.DefaultChoices ?? []);

    private void OnMultipleChoiceClear(object? sender, RoutedEventArgs e) => SetChoiceDefaultsOrClear([]);

    private void SetChoiceDefaultsOrClear(IReadOnlyList<int> choices)
    {
        if (_choiceSearchDraft is not null) SetSearchableChoiceSelection(choices);
        else SetMultipleChoiceSelection(choices);
    }

    private void SetMultipleChoiceSelection(IReadOnlyList<int> choices)
    {
        if (_multipleChoiceDraft is not { } draft || _submitted || _shown is not { } prompt) return;
        // Move focus before the button just used can become disabled.
        _multipleChoiceChecks.FirstOrDefault()?.Focus();
        draft.Selected.Clear();
        draft.Selected.AddRange(choices);
        _syncingMultipleChoices = true;
        try
        {
            for (var i = 0; i < _multipleChoiceChecks.Length; i++)
                _multipleChoiceChecks[i].IsChecked = draft.Selected.Contains(prompt.Choices[i].Index);
        }
        finally { _syncingMultipleChoices = false; }
        UpdateMultipleChoiceActions();
    }

    private void UpdateMultipleChoiceActions()
    {
        if (_shown?.Kind != HostPromptKind.MultipleChoice || _multipleChoiceDraft is not { } draft) return;
        HostMultipleChoiceCount.Text = $"{draft.Selected.Count} of {_multipleChoiceChecks.Length} selected";
        HostMultipleChoiceClear.IsEnabled = !_submitted && draft.Selected.Count > 0;
        HostMultipleChoiceDefaults.IsEnabled = !_submitted && _shown.DefaultChoices.Count > 0 &&
            !_shown.DefaultChoices.SequenceEqual(draft.Selected);
    }

    private sealed class MultipleChoiceDraft(IEnumerable<int> defaults)
    {
        public List<int> Selected { get; } = [.. defaults];
    }
}
