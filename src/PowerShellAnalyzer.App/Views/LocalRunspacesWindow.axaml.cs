using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class LocalRunspacesWindow : Window
{
    public LocalRunspacesWindow() => InitializeComponent();

    internal LocalRunspacesWindow(MainWindowViewModel workspace, Window owner, Action showDebugger) : this()
    {
        var viewModel = new LocalRunspacesViewModel(workspace, attached =>
        {
            Close();
            owner.Activate();
            if (attached)
            {
                showDebugger();
            }
        });
        DataContext = viewModel;
        Opened += (_, _) => viewModel.RefreshCommand.Execute(null);
        Closed += (_, _) => viewModel.Dispose();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
