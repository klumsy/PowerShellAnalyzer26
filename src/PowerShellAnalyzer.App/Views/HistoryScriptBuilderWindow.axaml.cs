using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class HistoryScriptBuilderWindow : Window
{
    public HistoryScriptBuilderWindow()
    {
        InitializeComponent();
        Opened += (_, _) => BuilderQuery.Focus();
        BuilderList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None &&
            FocusManager?.GetFocusedElement() is not CheckBox && BuilderList.SelectedItem is HistoryScriptRow row)
        {
            row.Included = !row.Included;
            e.Handled = true;
        }
    }

    private void OnCreateDraftClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is HistoryScriptBuilderViewModel { CanCreate: true } model)
            Close(model.Draft);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
