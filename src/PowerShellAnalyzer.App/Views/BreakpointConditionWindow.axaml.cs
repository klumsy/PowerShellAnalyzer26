using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class BreakpointConditionWindow : Window
{
    private readonly Func<string, BreakpointHitFilter?, Task<string?>>? _applyRules;
    private bool _isApplying;

    public BreakpointConditionWindow()
    {
        InitializeComponent();
        HitModePicker.SelectionChanged += (_, _) =>
        {
            UpdateHitCountInput();
            ConditionError.IsVisible = false;
        };
        HitCountInput.TextChanged += (_, _) => ConditionError.IsVisible = false;
        ConditionInput.TextChanged += (_, _) => ConditionError.IsVisible = false;
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                ConditionInput.Focus();
                ConditionInput.SelectAll();
            }
        }, DispatcherPriority.Input);
        Closing += (_, args) => args.Cancel |= _isApplying;
    }

    internal BreakpointConditionWindow(RunspaceTabViewModel runspace, BreakpointViewModel breakpoint,
        Func<string, BreakpointHitFilter?, Task<string?>> applyRules) : this(runspace.Name,
            breakpoint.Kind == BreakpointKind.Line ? $"{breakpoint.FileName}:{breakpoint.Location}" :
                $"{breakpoint.Trigger} / {breakpoint.ScopeLabel}",
            breakpoint.ScopeDetails, breakpoint.Condition, breakpoint.HitFilter, applyRules)
    {
        if (breakpoint.Kind == BreakpointKind.Variable)
            ConditionHint.Text = "Optional PowerShell expression using the value visible when PowerShell reports the access.";
        else if (breakpoint.Kind == BreakpointKind.Command)
            ConditionHint.Text = "Optional PowerShell expression evaluated where PowerShell reaches the command.";
    }

    internal BreakpointConditionWindow(string runspaceName, string location, string? path, string? condition,
        BreakpointHitFilter? filter, Func<string, BreakpointHitFilter?, Task<string?>> applyRules) : this()
    {
        _applyRules = applyRules;
        ConditionLocation.Text = $"{runspaceName} / {location}";
        ToolTip.SetTip(ConditionLocation, path);
        ConditionInput.Text = condition;
        if (filter is { } hitFilter)
        {
            HitModePicker.SelectedItem = HitModePicker.Items.OfType<ComboBoxItem>()
                .First(item => Equals(item.Tag, hitFilter.Mode));
            HitCountInput.Text = hitFilter.Count.ToString(CultureInfo.InvariantCulture);
        }
    }

    private BreakpointHitMode? HitMode =>
        HitModePicker.SelectedItem is ComboBoxItem { Tag: BreakpointHitMode mode } ? mode : null;

    private async void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (_isApplying || _applyRules is null)
        {
            return;
        }

        BreakpointHitFilter? hitFilter = null;
        if (HitMode is { } mode)
        {
            if (!int.TryParse(HitCountInput.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1)
            {
                ShowError("Enter a positive whole number for the hit count.", HitCountInput);
                return;
            }
            hitFilter = new(mode, count);
        }

        _isApplying = true;
        ConditionError.IsVisible = false;
        SetEditingEnabled(false);
        string? error;
        try
        {
            error = await _applyRules(ConditionInput.Text ?? string.Empty, hitFilter);
        }
        finally
        {
            _isApplying = false;
            SetEditingEnabled(true);
        }

        if (error is null)
        {
            Close();
        }
        else
        {
            ShowError(error, ConditionInput);
        }
    }

    private void SetEditingEnabled(bool enabled)
    {
        ConditionInput.IsEnabled = enabled;
        HitModePicker.IsEnabled = enabled;
        UpdateHitCountInput();
        ApplyConditionButton.IsEnabled = enabled;
        CancelConditionButton.IsEnabled = enabled;
    }

    private void UpdateHitCountInput() => HitCountInput.IsEnabled = !_isApplying && HitMode is not null;

    private void ShowError(string error, TextBox input)
    {
        ConditionError.Text = error;
        ConditionError.IsVisible = true;
        input.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
