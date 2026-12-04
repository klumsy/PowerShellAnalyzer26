using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunnableRegionWindow : Window
{
    private RunnableRegionPlan? _plan;

    public RunnableRegionWindow() => InitializeComponent();

    internal RunnableRegionWindow(string document, RunnableRegionPlan plan) : this()
    {
        _plan = plan;
        var lines = plan.FirstLine == plan.LastLine ? $"line {plan.FirstLine}" : $"lines {plan.FirstLine}-{plan.LastLine}";
        RegionSource.Text = $"{document}  /  {lines}";
        ToolTip.SetTip(RegionSource, RegionSource.Text);
        RegionKey.ItemsSource = Enumerable.Range(1, 9).Where(key => !plan.UsedKeys.Contains(key)).Select(key => new Choice(key)).ToArray();
        RegionKey.SelectedIndex = 0;
        OccupiedRegionKeys.Text = plan.UsedKeys.Count == 0 ? "No shortcuts assigned in this file." :
            "Already assigned: " + string.Join(", ", plan.UsedKeys.Select(key => $"Ctrl+{key}"));
        RegionTitle.TextChanged += (_, _) => CreateRegion.IsEnabled = RunnableRegionPlan.IsValidTitle(RegionTitle.Text ?? "");
        Opened += (_, _) => RegionTitle.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        if (RegionKey.SelectedItem is Choice choice && _plan?.CreateEdit(choice.Key, RegionTitle.Text ?? "") is { } edit) Close(edit);
    }

    private sealed record Choice(int Key)
    {
        public override string ToString() => $"Ctrl+{Key}";
    }
}
