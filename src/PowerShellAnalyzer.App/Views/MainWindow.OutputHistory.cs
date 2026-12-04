using System.ComponentModel;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private OutputHistoryWindow? _outputHistory;

    private async void OnOutputHistoryClick(object? sender, RoutedEventArgs e) => await ShowOutputHistoryAsync();

    internal async Task ShowOutputHistoryAsync(RecordedPipelineOutput? selected = null)
    {
        if (!IsVisible || _outputHistory is not null || DataContext is not MainWindowViewModel owner ||
            owner.SelectedRunspace is not { HasOutputHistory: true, IsRetired: false } runspace) return;

        var lifetime = runspace.OutputHistoryLifetime;
        var runs = runspace.CaptureOutputHistory();
        if (selected is not null && !runs.Any(run => ReferenceEquals(run, selected))) return;
        var history = new OutputHistoryViewModel(runspace.Name, runs, runspace.CanRevealOutputCommand);
        if (selected is not null) history.SelectedRun = selected;
        var dialog = new OutputHistoryWindow
        {
            DataContext = history
        };
        _outputHistory = dialog;
        owner.PropertyChanged += Validate;
        runspace.PropertyChanged += Validate;
        DataContextChanged += ValidateContext;
        try
        {
            var run = await ShowKeyboardDialogAsync<RecordedPipelineOutput?>(dialog);
            if (run is not null && IsCurrent() && runspace.CanRevealOutputCommand(run) &&
                runspace.FindConsoleCommand(run.ConsoleExecutionId) is { } block)
                RunspaceWorkspace.RevealProducingCommand(runspace, block);
        }
        finally
        {
            DataContextChanged -= ValidateContext;
            runspace.PropertyChanged -= Validate;
            owner.PropertyChanged -= Validate;
            _outputHistory = null;
        }

        void Validate(object? sender, PropertyChangedEventArgs e) => ValidateContext(sender, e);
        void ValidateContext(object? sender, EventArgs e)
        {
            if (dialog.IsVisible && !IsCurrent()) dialog.Close();
        }

        bool IsCurrent() => IsVisible && ReferenceEquals(DataContext, owner) && ReferenceEquals(owner.SelectedRunspace, runspace) &&
            ReferenceEquals(lifetime, runspace.OutputHistoryLifetime) && !runspace.IsRetired;
    }
}
