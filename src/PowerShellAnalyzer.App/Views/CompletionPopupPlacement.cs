namespace PowerShellAnalyzer.App.Views;

internal static class CompletionPopupPlacement
{
    internal const double PreferredWidth = 320;
    private const double MinimumReadableWidth = 200;
    private const double Inset = 4;

    internal static double EditorWidth(double viewportWidth) => viewportWidth >= MinimumReadableWidth + 2 * Inset
        ? Math.Min(PreferredWidth, Math.Floor(viewportWidth - 2 * Inset)) : PreferredWidth;

    internal static double ConstrainAnchorX(double anchorX, double viewportWidth, double popupWidth)
    {
        // Keep the list readable in a cramped pane by letting the window positioner handle it.
        return popupWidth > 0 && viewportWidth >= popupWidth + 2 * Inset
            ? Math.Clamp(anchorX, Inset, viewportWidth - popupWidth - Inset)
            : anchorX;
    }
}
