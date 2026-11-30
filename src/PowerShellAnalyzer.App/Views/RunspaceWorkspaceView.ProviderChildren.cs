using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private async void OnProviderChildKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None ||
            ProviderChildGrid.SelectedItem is not ProviderItemViewModel child ||
            (e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) is not null ||
            DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        e.Handled = true;
        await vm.ActivateProviderChildAsync(child);
    }

    private async void OnProviderChildDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is ProviderItemViewModel child &&
            DataContext is MainWindowViewModel vm)
        {
            e.Handled = true;
            await vm.ActivateProviderChildAsync(child);
        }
    }
}
