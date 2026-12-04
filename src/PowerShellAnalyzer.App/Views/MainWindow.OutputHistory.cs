using System.ComponentModel;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private OutputHistoryWindow? _outputHistory;

    private async void OnOutputHistoryClick(object? sender, RoutedEventArgs e) => await ShowOutputHistoryAsync();

    internal async Task ShowOutputHistoryAsync()
    {
        if (!IsVisible || _outputHistory is not null || DataContext is not MainWindowViewModel owner ||
            owner.SelectedRunspace is not { HasOutputHistory: true, IsRetired: false } runspace) return;

        var lifetime = runspace.OutputHistoryLifetime;
        var dialog = new OutputHistoryWindow
        {
            DataContext = new OutputHistoryViewModel(runspace.Name, runspace.CaptureOutputHistory())
        };
        _outputHistory = dialog;
        owner.PropertyChanged += Validate;
        runspace.PropertyChanged += Validate;
        DataContextChanged += ValidateContext;
        try
        {
            await ShowKeyboardDialogAsync<object?>(dialog);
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
            if (dialog.IsVisible && (!ReferenceEquals(DataContext, owner) || !ReferenceEquals(owner.SelectedRunspace, runspace) ||
                !ReferenceEquals(lifetime, runspace.OutputHistoryLifetime) || runspace.IsRetired)) dialog.Close();
        }
    }
}
