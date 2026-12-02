using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ScriptLaunchWindow : Window
{
    private Func<Window, Task<string?>>? _pickDirectory;
    private bool _checking;
    private bool _configureOnly;

    public ScriptLaunchWindow() => InitializeComponent();

    internal ScriptLaunchWindow(MainWindowViewModel.ScriptLaunchTarget target, bool preferDebug,
        Func<Window, Task<string?>> pickDirectory) : this()
    {
        LaunchRunButton.IsDefault = !preferDebug;
        LaunchDebugButton.IsDefault = preferDebug;
        InitializeSettings(target.Title, $"Launch in {target.Runspace}", target.Previous, target.Profiles, pickDirectory);
    }

    internal ScriptLaunchWindow(OwnedScriptDebuggerViewModel debugger, Func<Window, Task<string?>>? pickDirectory) : this()
    {
        _configureOnly = true;
        Title = "Private Debug Launch Settings";
        LaunchRunButton.IsVisible = false;
        LaunchDebugButton.Content = "Use Settings";
        LaunchDebugButton.IsDefault = true;
        LaunchDirectory.PlaceholderText = "Use the private runspace's initial location";
        LaunchDirectoryNote.Text = "This location applies only to the private runspace.";
        InitializeSettings(debugger.SourceName, "Configure the private debugger. Nothing starts until you choose Start.",
            debugger.PendingLaunchSettings, debugger.LaunchProfiles, pickDirectory);
    }

    private void InitializeSettings(string title, string caption, ScriptLaunchOptions? previous,
        MainWindowViewModel.ScriptLaunchProfileAccess? profiles, Func<Window, Task<string?>>? pickDirectory)
    {
        _pickDirectory = pickDirectory;
        LaunchTitle.Text = title;
        LaunchRunspace.Text = caption;
        if (previous is not null) ApplyOptions(previous);
        ConfigureProfiles(profiles);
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
