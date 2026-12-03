using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class WatchCompletionPicker : UserControl
{
    private static readonly CommandTextEditService Edit = new();
    private TextBox? _input;
    private Func<WatchCompletionScope?>? _capture;
    private CancellationTokenSource? _pending;
    private Draft? _shown;
    private Window? _window;

    public WatchCompletionPicker() => InitializeComponent();

    internal void Configure(TextBox input, Func<WatchCompletionScope?> capture)
    {
        _input = input;
        _capture = capture;
        WatchSuggestions.PlacementTarget = input;
        input.TextChanged += (_, _) => Dismiss();
        input.LostFocus += (_, _) => Dismiss();
        input.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.CaretIndexProperty || change.Property == DataContextProperty) Dismiss();
        };
        input.LayoutUpdated += (_, _) => UpdatePopup();
        WatchSuggestionList.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual visual && (visual is ListBoxItem || visual.FindAncestorOfType<ListBoxItem>() is not null)) Accept();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Deactivated += OnWindowDeactivated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.Deactivated -= OnWindowDeactivated;
        _window = null;
        Dismiss();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => Dismiss();

    internal async Task<bool> HandleKeyAsync(KeyEventArgs e)
    {
        if (e.Handled || _input?.IsFocused != true) return false;
        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.Control })
        {
            e.Handled = true;
            await ShowAsync();
            return true;
        }

        if (e.KeyModifiers != KeyModifiers.None || _pending is null && _shown is null) return false;
        switch (e.Key)
        {
            case Key.Escape:
                Dismiss();
                return e.Handled = true;
            case Key.Tab or Key.Enter:
                if (_shown is not null) Accept();
                return e.Handled = true;
            case Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End when _shown is not null:
                var list = WatchSuggestionList;
                var index = e.Key switch
                {
                    Key.Up => list.SelectedIndex - 1,
                    Key.Down => list.SelectedIndex + 1,
                    Key.PageUp => list.SelectedIndex - 6,
                    Key.PageDown => list.SelectedIndex + 6,
                    Key.Home => 0,
                    _ => list.ItemCount - 1
                };
                list.SelectedIndex = Math.Clamp(index, 0, list.ItemCount - 1);
                list.ScrollIntoView(list.SelectedIndex);
                return e.Handled = true;
            default:
                return false;
        }
    }

    private async Task ShowAsync()
    {
        if (_pending is not null) return;
        Dismiss();
        if (_input is not { Text: { Length: > 0 and <= OwnedDebuggerWatchValue.ExpressionLimit } text, IsReadOnly: false } input ||
            _capture?.Invoke() is not { } scope) return;

        var draft = new Draft(scope, text, input.CaretIndex);
        using var pending = new CancellationTokenSource();
        _pending = pending;
        try
        {
            var items = await scope.CompleteAsync(text, draft.Caret, pending.Token);
            if (pending.IsCancellationRequested || !IsCurrent(draft)) return;
            var rows = items.Where(item => item.ReplacementIndex >= 0 && item.ReplacementIndex <= draft.Caret &&
                item.ReplacementLength >= draft.Caret - item.ReplacementIndex &&
                item.ReplacementLength <= text.Length - item.ReplacementIndex && !string.IsNullOrWhiteSpace(item.CompletionText))
                .Take(256).Select(item => new CompletionSuggestionViewModel(item)).ToArray();
            if (rows.Length == 0) return;
            _shown = draft;
            WatchSuggestionList.ItemsSource = rows;
            WatchSuggestionList.SelectedIndex = 0;
            UpdatePopup();
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (InvalidOperationException) when (!IsCurrent(draft)) { }
        finally
        {
            _pending = null;
        }
    }

    private bool IsCurrent(Draft draft) => _input is { IsFocused: true, IsEffectivelyVisible: true, IsReadOnly: false } input &&
        input.Text == draft.Text && input.CaretIndex == draft.Caret && draft.Scope.IsCurrent();

    private void UpdatePopup()
    {
        if (_shown is not { } draft) return;
        if (!IsCurrent(draft) || TopLevel.GetTopLevel(_input!) is not { } top)
        {
            Dismiss();
            return;
        }

        WatchSuggestions.Width = Math.Min(Math.Max(200, _input!.Bounds.Width),
            Math.Min(CompletionPopupPlacement.PreferredWidth, Math.Max(0, top.ClientSize.Width - 8)));
        WatchSuggestions.IsOpen = WatchSuggestions.Width >= 96;
    }

    private void Accept()
    {
        if (_shown is not { } draft || !IsCurrent(draft) || WatchSuggestionList.SelectedItem is not CompletionSuggestionViewModel row)
        {
            Dismiss();
            return;
        }
        var result = Edit.ApplyCompletion(draft.Text, row.Item, draft.Caret);
        Dismiss();
        if (result.Text.Length > OwnedDebuggerWatchValue.ExpressionLimit) return;
        _input!.SetCurrentValue(TextBox.TextProperty, result.Text);
        _input.CaretIndex = result.CaretIndex;
        _input.SelectionStart = _input.SelectionEnd = result.CaretIndex;
    }

    private void Dismiss()
    {
        _pending?.Cancel();
        _shown = null;
        WatchSuggestions.IsOpen = false;
        WatchSuggestionList.ItemsSource = null;
    }

    private sealed record Draft(WatchCompletionScope Scope, string Text, int Caret);
}
