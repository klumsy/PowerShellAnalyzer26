using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ScriptLaunchWindow : Window
{
    private Func<Window, Task<string?>>? _pickDirectory;
    private bool _checking;

    public ScriptLaunchWindow() => InitializeComponent();

    internal ScriptLaunchWindow(MainWindowViewModel.ScriptLaunchTarget target, bool preferDebug,
        Func<Window, Task<string?>> pickDirectory) : this()
    {
        _pickDirectory = pickDirectory;
        LaunchTitle.Text = target.Title;
        LaunchRunspace.Text = $"Launch in {target.Runspace}";
        LaunchRunButton.IsDefault = !preferDebug;
        LaunchDebugButton.IsDefault = preferDebug;
        if (target.Previous is { } previous) ApplyOptions(previous);
        ConfigureProfiles(target.Profiles);
        Opened += (_, _) => LaunchDirectory.Focus();
    }

    private async void OnRunClick(object? sender, RoutedEventArgs e) => await AcceptAsync(debug: false);
    private async void OnDebugClick(object? sender, RoutedEventArgs e) => await AcceptAsync(debug: true);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (_checking || _pickDirectory is not { } pick)
            return;

        SetChecking(true);
        try
        {
            if (await pick(this) is { } selected && IsVisible)
                LaunchDirectory.Text = selected;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or InvalidOperationException)
        {
            if (IsVisible)
                LaunchFeedback.Text = "Could not open the folder picker. Enter the absolute path instead.";
        }
        finally
        {
            if (IsVisible)
            {
                SetChecking(false);
                LaunchDirectory.Focus();
            }
        }
    }

    private async Task AcceptAsync(bool debug)
    {
        if (_checking)
            return;
        if (!ScriptLaunchOptions.TryParse(LaunchDirectory.Text, LaunchNamed.Text, LaunchPositional.Text,
                out var options, out var error))
        {
            LaunchFeedback.Text = error;
            return;
        }

        if (options.WorkingDirectory is { } directory)
        {
            SetChecking(true);
            var exists = await Task.Run(() => Directory.Exists(directory));
            if (!IsVisible)
                return;
            SetChecking(false);
            if (!exists)
            {
                LaunchFeedback.Text = "The working directory does not exist or is inaccessible.";
                LaunchDirectory.Focus();
                return;
            }
        }
        Close(new ScriptLaunchChoice(options, debug));
    }

    private void SetChecking(bool value)
    {
        _checking = value;
        LaunchInputs.IsEnabled = !value;
        LaunchRunButton.IsEnabled = !value;
        LaunchDebugButton.IsEnabled = !value;
    }

    private void ApplyOptions(ScriptLaunchOptions options)
    {
        LaunchDirectory.Text = options.WorkingDirectory;
        LaunchNamed.Text = options.NamedArguments.GetRawText();
        LaunchPositional.Text = options.PositionalArguments.GetRawText();
    }

    internal sealed record ScriptLaunchChoice(ScriptLaunchOptions Options, bool Debug);
}
