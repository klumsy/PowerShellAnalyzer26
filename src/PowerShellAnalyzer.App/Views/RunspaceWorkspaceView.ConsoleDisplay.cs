using System.Globalization;
using Avalonia.Media;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    public static FontFamily ConsoleFontFamily { get; } = new("Cascadia Code, Menlo, Monaco, Consolas, monospace");

    private void ConfigureConsoleDisplay() => ResultTabControl.SizeChanged += (_, change) =>
    {
        if (change.WidthChanged) RefreshConsoleFit();
    };

    internal void RefreshConsoleFit()
    {
        if (_trackedRunspace is { ConsoleDisplaySettings.WidthMode: ConsoleWidthMode.Fit } runspace &&
            MeasureConsoleFit(runspace.ConsoleFontSize) is { } columns)
            runspace.UpdateFittedConsoleColumns(columns);
    }

    internal int? MeasureConsoleFit(int fontSize)
    {
        // Reserve the transcript's two insets, the vertical scrollbar, and rounding at the edge.
        const double transcriptInsets = 26;
        var width = ResultTabControl.Bounds.Width - transcriptInsets;
        if (!double.IsFinite(width) || width <= 0) return null;
        var typeface = new Typeface(ConsoleFontFamily);
        var cell = new FormattedText("00000000", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, fontSize, Brushes.White).Width / 8;
        return cell > 0 ? (int)Math.Clamp(Math.Floor(width / cell), ConsoleOutputWidth.Minimum, ConsoleOutputWidth.Maximum) : null;
    }
}
