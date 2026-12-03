using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class BreakpointSetReviewWindow : Window
{
    public BreakpointSetReviewWindow()
    {
        InitializeComponent();
        Opened += (_, _) => CancelBreakpointSetButton.Focus();
    }

    internal BreakpointSetReviewWindow(string runspace, IReadOnlyList<BreakpointSetReviewRow> rows) : this()
    {
        var count = rows.Count(row => row.Reason is null);
        ReviewSummary.Text = $"{count} ready, {rows.Count - count} skipped | {runspace}";
        ReviewedSetRows.ItemsSource = rows.Select(Describe).ToArray();
        ConfirmBreakpointSetButton.IsEnabled = count > 0;
    }

    internal bool Confirmed { get; private set; }

    private void OnCancel(object? sender, RoutedEventArgs args) => Close();

    private void OnConfirm(object? sender, RoutedEventArgs args)
    {
        if (!ConfirmBreakpointSetButton.IsEnabled) return;
        Confirmed = true;
        Close();
    }

    private static BreakpointSetReviewDisplay Describe(BreakpointSetReviewRow row)
    {
        var entry = row.Entry;
        var target = entry.Kind switch
        {
            BreakpointKind.Line => $"{entry.RelativePath}:{entry.Line}" + (entry.Column > 0 ? $":{entry.Column}" : ""),
            BreakpointKind.Variable => $"Variable {entry.Target} ({entry.Access ?? VariableBreakpointAccess.Write})",
            _ => $"Command {entry.Target}"
        };
        if (entry.Kind != BreakpointKind.Line && entry.RelativePath is { } scope) target += $" | {scope}";
        var rule = entry.Tracepoint is { } trace ? $"{(trace.UseCapturePlaceholders ? "Trace template" : "Trace")}: {trace.Message}\nCapture: {string.Join(", ", trace.Variables)}" :
            string.Join("\n", new[] { entry.Condition is { } condition ? $"Condition: {condition}" : null,
                entry.HitFilter is { } hits ? $"Hits: {hits.Mode} {hits.Count}" : null }.Where(value => value is not null));
        return new(target, row.Reason is null ? "Ready" : "Skipped", row.Reason ?? (rule.Length > 0 ? rule : "No action rule"));
    }
}

public sealed record BreakpointSetReviewDisplay(string Target, string State, string Rule);
