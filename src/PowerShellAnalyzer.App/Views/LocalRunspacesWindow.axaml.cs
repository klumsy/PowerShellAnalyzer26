using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class LocalRunspacesWindow : Window
{
    public LocalRunspacesWindow() => InitializeComponent();

    internal LocalRunspacesWindow(MainWindowViewModel workspace, Window owner) : this()
    {
        var viewModel = new LocalRunspacesViewModel(workspace, () =>
        {
            Close();
            owner.Activate();
        });
        DataContext = viewModel;
        Opened += (_, _) => viewModel.RefreshCommand.Execute(null);
        Closed += (_, _) => viewModel.Dispose();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
