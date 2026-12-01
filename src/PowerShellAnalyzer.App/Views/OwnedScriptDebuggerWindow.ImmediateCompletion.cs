using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private void ConfigureOwnedImmediateCompletion()
    {
        OwnedDebugImmediateInput.LostFocus += (_, _) => _debuggerOwner?.DismissImmediateCompletion();
        Deactivated += (_, _) => _debuggerOwner?.DismissImmediateCompletion();
        OwnedDebugImmediateInput.GetObservable(TextBox.CaretIndexProperty)
            .Subscribe(_ => _debuggerOwner?.DismissImmediateCompletion());
        OwnedDebugImmediateInput.LayoutUpdated += (_, _) => PresentOwnedImmediateCompletion();
        OwnedDebugImmediateSuggestionList.DoubleTapped += (_, e) =>
        {
            if (_debuggerOwner is { } debugger && e.Source is Visual row &&
                (row is ListBoxItem || row.FindAncestorOfType<ListBoxItem>() is not null))
            {
                AcceptOwnedImmediateCompletion(debugger);
            }
        };
    }

    private async Task<bool> HandleOwnedImmediateCompletionKeyAsync(OwnedScriptDebuggerViewModel debugger, KeyEventArgs e)
    {
        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.Control })
        {
            e.Handled = true;
            DismissOwnedImmediateSignature();
            await debugger.CompleteImmediateAsync(OwnedDebugImmediateInput.CaretIndex);
            return true;
        }
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && debugger.HasImmediateCompletion)
        {
            debugger.DismissImmediateCompletion();
            e.Handled = true;
            return true;
        }
        if (!OwnedDebugImmediateSuggestions.IsOpen)
        {
            return false;
        }
        if (OwnedDebugImmediateCompletionDetails.TryPageDetails(e))
        {
            return true;
        }
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return false;
        }

        if (e.Key is Key.Tab or Key.Enter)
        {
            e.Handled = true;
            AcceptOwnedImmediateCompletion(debugger);
            return true;
        }
        var list = OwnedDebugImmediateSuggestionList;
        if (list.ItemCount == 0)
        {
            return false;
        }
        var page = list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is
            { Viewport.Height: > 0, Extent.Height: > 0 } scroll
                ? Math.Max(1, (int)Math.Ceiling(list.ItemCount * Math.Min(1, scroll.Viewport.Height / scroll.Extent.Height))) : 1;
        var index = e.Key switch
        {
            Key.Up => list.SelectedIndex - 1,
            Key.Down => list.SelectedIndex + 1,
            Key.Home => 0,
            Key.End => list.ItemCount - 1,
            Key.PageUp => list.SelectedIndex - page,
            Key.PageDown => list.SelectedIndex + page,
            _ => (int?)null
        };
        if (index is not { } selected)
        {
            return false;
        }
        e.Handled = true;
        list.SelectedIndex = Math.Clamp(selected, 0, list.ItemCount - 1);
        list.ScrollIntoView(list.SelectedIndex);
        return true;
    }

    private void AcceptOwnedImmediateCompletion(OwnedScriptDebuggerViewModel debugger)
    {
        if (OwnedDebugImmediateSuggestions.IsOpen &&
            debugger.AcceptImmediateCompletion(OwnedDebugImmediateInput.CaretIndex) is { } edit)
        {
            OwnedDebugImmediateInput.CaretIndex = edit.CaretIndex;
            OwnedDebugImmediateInput.Focus();
        }
    }

    private void PresentOwnedImmediateCompletion()
    {
        var input = OwnedDebugImmediateInput;
        var popup = OwnedDebugImmediateSuggestions;
        if (!IsVisible || !input.IsFocused || !input.IsEffectivelyVisible ||
            _debuggerOwner?.HasImmediateSuggestionsAt(input.CaretIndex) != true)
        {
            popup.IsOpen = false;
            return;
        }
        if (input.Bounds.Width <= 0 || input.TranslatePoint(default, this) is not { } origin ||
            input.TranslatePoint(default, OwnedDebugImmediatePane) is not { } inPane)
        {
            return;
        }

        var presenter = input.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        var caret = presenter?.TranslatePoint(presenter.TextLayout.HitTestTextPosition(input.CaretIndex).TopLeft, input)?.X ?? 0;
        // At minimum size the box is shorter than the pane. Anchor to the caret only
        // when the entire picker can stay out of the adjacent Locals/Watch pane.
        var available = Math.Max(0, OwnedDebugImmediatePane.Bounds.Width - inPane.X - 4);
        var width = Math.Min(CompletionPopupPlacement.PreferredWidth, available);
        var anchor = Math.Clamp(caret, 0, Math.Min(input.Bounds.Width, available - width));
        popup.PlacementRect = new Rect(anchor, 0, 1, input.Bounds.Height);
        popup.Width = width;
        popup.MaxHeight = Math.Clamp(Math.Max(origin.Y, ClientSize.Height - origin.Y - input.Bounds.Height), 0, 168);
        OwnedDebugImmediateCompletionDetails.IsVisible = popup.MaxHeight >= OwnedDebugImmediateCompletionDetails.MaxHeight + 24;
        popup.IsOpen = popup.Width >= 96 && popup.MaxHeight >= 28;
    }
}
