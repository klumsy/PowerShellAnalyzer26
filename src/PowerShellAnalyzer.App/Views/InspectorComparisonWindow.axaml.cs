using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorComparisonWindow : Window
{
    public InspectorComparisonWindow()
    {
        InitializeComponent();
        Opened += (_, _) => (DataContext is InspectorComparisonViewModel { IsResultComparison: true }
            ? (Control)ComparisonFilter : ComparisonShowSame).Focus(NavigationMethod.Tab);
        AddHandler(KeyDownEvent, OnComparisonKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnComparisonKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
