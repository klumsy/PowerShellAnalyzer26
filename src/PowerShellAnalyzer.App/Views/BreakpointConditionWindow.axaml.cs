using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class BreakpointConditionWindow : Window
{
    private readonly Func<string, Task<string?>>? _applyCondition;
    private bool _isApplying;

    public BreakpointConditionWindow()
    {
        InitializeComponent();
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

    internal BreakpointConditionWindow(RunspaceTabViewModel runspace, LineBreakpointViewModel breakpoint,
        Func<string, Task<string?>> applyCondition) : this()
    {
        _applyCondition = applyCondition;
        ConditionLocation.Text = $"{runspace.Name} / {breakpoint.FileName}:{breakpoint.Location}";
        ToolTip.SetTip(ConditionLocation, breakpoint.Path);
        ConditionInput.Text = breakpoint.Condition;
    }

    private async void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (_isApplying || _applyCondition is null)
        {
            return;
        }

        _isApplying = true;
        ConditionError.IsVisible = false;
        SetEditingEnabled(false);
        string? error;
        try
        {
            error = await _applyCondition(ConditionInput.Text ?? string.Empty);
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
            ConditionError.Text = error;
            ConditionError.IsVisible = true;
            ConditionInput.Focus();
        }
    }

    private void SetEditingEnabled(bool enabled)
    {
        ConditionInput.IsEnabled = enabled;
        ApplyConditionButton.IsEnabled = enabled;
        CancelConditionButton.IsEnabled = enabled;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
