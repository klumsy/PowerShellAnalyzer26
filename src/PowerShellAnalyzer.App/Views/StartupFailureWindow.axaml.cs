using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class StartupFailureWindow : Window
{
    public StartupFailureWindow() => InitializeComponent();

    internal StartupFailureWindow(StartupFailure failure) : this()
    {
        StartupHeadline.Text = failure.Headline;
        StartupInstructions.Text = failure.Guidance;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
