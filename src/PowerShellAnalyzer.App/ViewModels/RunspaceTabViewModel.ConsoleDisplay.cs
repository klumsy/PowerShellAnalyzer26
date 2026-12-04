using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal enum ConsoleWidthMode { Host, Fit, Fixed }

internal sealed record ConsoleDisplay(ConsoleWidthMode WidthMode, int FixedColumns, int FontSize)
{
    internal static ConsoleDisplay Default { get; } = new(ConsoleWidthMode.Host, 120, 11);
    internal const int MinFontSize = 10;
    internal const int MaxFontSize = 22;
}

public sealed partial class RunspaceTabViewModel
{
    private ConsoleDisplay _consoleDisplay = ConsoleDisplay.Default;
    private int? _fittedConsoleColumns;

    internal ConsoleDisplay ConsoleDisplaySettings
    {
        get => _consoleDisplay;
        set
        {
            if (!SetProperty(ref _consoleDisplay, value)) return;
            OnPropertyChanged(nameof(ConsoleFontSize));
            OnPropertyChanged(nameof(ConsoleInputFontSize));
            OnPropertyChanged(nameof(ConsoleInputLineHeight));
            OnPropertyChanged(nameof(ConsoleInputHeight));
            OnPropertyChanged(nameof(ConsoleInputMaximumHeight));
        }
    }

    public int ConsoleFontSize => _consoleDisplay.FontSize;
    public double ConsoleInputFontSize => ConsoleFontSize == ConsoleDisplay.Default.FontSize ? 11.5 : ConsoleFontSize;
    public double ConsoleInputLineHeight => Math.Ceiling(ConsoleInputFontSize * 1.3);
    public double ConsoleInputHeight => Math.Max(24, ConsoleInputLineHeight + 6);
    public double ConsoleInputMaximumHeight => IsDebuggerStopped ? ConsoleInputHeight : ConsoleInputHeight + 4 * ConsoleInputLineHeight;

    internal void UpdateFittedConsoleColumns(int columns) => _fittedConsoleColumns = ConsoleOutputWidth.Clamp(columns);

    internal int? ConsoleColumnsForExecution => _consoleDisplay.WidthMode switch
    {
        ConsoleWidthMode.Fit => _fittedConsoleColumns,
        ConsoleWidthMode.Fixed => _consoleDisplay.FixedColumns,
        _ => null
    };
}
