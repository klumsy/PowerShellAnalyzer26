using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ConsoleDisplayWindow : Window
{
    private readonly Func<int, int?> _measureFit;

    public ConsoleDisplayWindow() : this("Runspace", ConsoleDisplay.Default, _ => null) { }

    internal ConsoleDisplayWindow(string runspace, ConsoleDisplay initial, Func<int, int?> measureFit)
    {
        _measureFit = measureFit;
        InitializeComponent();
        ConsoleDisplayHeading.Text = $"Console Display: {runspace}";
        FixedConsoleColumns.Minimum = ConsoleOutputWidth.Minimum;
        FixedConsoleColumns.Maximum = ConsoleOutputWidth.Maximum;
        ConsoleDisplayFontSize.Minimum = ConsoleDisplay.MinFontSize;
        ConsoleDisplayFontSize.Maximum = ConsoleDisplay.MaxFontSize;
        SetDraft(initial);
        ConsoleWidthModePicker.SelectionChanged += (_, _) => UpdatePreview();
        FixedConsoleColumns.ValueChanged += (_, _) => UpdatePreview();
        ConsoleDisplayFontSize.ValueChanged += (_, _) => UpdatePreview();
        Opened += (_, _) => ConsoleWidthModePicker.Focus();
    }

    private void SetDraft(ConsoleDisplay display)
    {
        ConsoleWidthModePicker.SelectedIndex = (int)display.WidthMode;
        FixedConsoleColumns.Value = display.FixedColumns;
        ConsoleDisplayFontSize.Value = display.FontSize;
        UpdatePreview();
    }

    private ConsoleDisplay? ReadDraft()
    {
        var mode = (ConsoleWidthMode)ConsoleWidthModePicker.SelectedIndex;
        if (!Enum.IsDefined(mode) || ConsoleDisplayFontSize.Value is not (>= ConsoleDisplay.MinFontSize and <= ConsoleDisplay.MaxFontSize) ||
            mode == ConsoleWidthMode.Fixed && FixedConsoleColumns.Value is not (>= ConsoleOutputWidth.Minimum and <= ConsoleOutputWidth.Maximum))
            return null;
        return new(mode, (int)Math.Round(FixedConsoleColumns.Value ?? ConsoleDisplay.Default.FixedColumns),
            (int)Math.Round(ConsoleDisplayFontSize.Value.Value));
    }

    private void UpdatePreview()
    {
        FixedConsoleColumns.IsVisible = FixedConsoleColumnsLabel.IsVisible =
            ConsoleWidthModePicker.SelectedIndex == (int)ConsoleWidthMode.Fixed;
        var draft = ReadDraft();
        ApplyConsoleDisplay.IsEnabled = draft is not null;
        if (draft is null) return;
        ConsoleDisplayPreview.FontSize = draft.FontSize;
        ConsoleWidthSummary.Text = draft.WidthMode switch
        {
            ConsoleWidthMode.Fit => _measureFit(draft.FontSize) is { } columns
                ? $"Fits about {columns} columns at the current pane size." : "Fits the pane when it is visible.",
            ConsoleWidthMode.Fixed => $"Formats new console output at {draft.FixedColumns} columns.",
            _ => "Uses the width reported by the PowerShell host."
        };
    }

    private void OnRestoreDefaults(object? sender, RoutedEventArgs e) => SetDraft(ConsoleDisplay.Default);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (ReadDraft() is { } draft) Close(draft);
    }
}
