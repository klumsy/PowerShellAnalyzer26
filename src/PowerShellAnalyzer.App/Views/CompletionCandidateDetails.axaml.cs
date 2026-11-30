using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class CompletionCandidateDetails : UserControl
{
    public CompletionCandidateDetails()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => DetailsScroller.ScrollToHome();
    }

    internal bool TryPageDetails(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.PageUp or Key.PageDown) ||
            !IsEffectivelyVisible || DataContext is not CompletionSuggestionViewModel)
        {
            return false;
        }

        var viewport = DetailsScroller.Viewport.Height;
        var end = DetailsScroller.Extent.Height - viewport;
        if (viewport > 0 && end > 0)
        {
            var line = CandidateDetails.LineHeight;
            var page = Math.Max(line, viewport - line);
            var offset = DetailsScroller.Offset;
            var next = offset.Y + (e.Key == Key.PageDown ? page : -page);
            DetailsScroller.Offset = new Vector(offset.X, Math.Clamp(next, 0, end));
        }

        // Don't leak the modified key to the list or input, even at the end of the details.
        e.Handled = true;
        return true;
    }
}
