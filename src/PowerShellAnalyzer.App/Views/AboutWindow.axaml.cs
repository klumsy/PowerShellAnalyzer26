using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var assembly = typeof(AboutWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+', 2)[0]
            ?? assembly.GetName().Version?.ToString(3);
        AboutVersion.Text = $"Version {version}";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
