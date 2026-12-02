using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RuleCorrectionWindow : Window
{
    public RuleCorrectionWindow()
    {
        InitializeComponent();
        Opened += (_, _) => CancelCorrection.Focus();
    }

    internal RuleCorrectionWindow(string rule, ScriptRuleCorrection correction) : this()
    {
        CorrectionRule.Text = rule;
        CorrectionDescription.Text = correction.Description;
        CorrectionBefore.Text = correction.Before.Length == 0 ? "(nothing at insertion point)" : correction.Before;
        CorrectionAfter.Text = correction.After.Length == 0 ? "(removed)" : correction.After;
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
