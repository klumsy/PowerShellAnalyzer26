using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceProfileWindow : Window
{
    private const string DraftAdvice = "Run only trusted code. Turn off automatic execution to keep the script without running it.";
    private readonly CancellationTokenSource _lifetime = new();
    private RunspaceStartupProfile? _reviewed;
    private bool _busy;

    public RunspaceProfileWindow()
    {
        InitializeComponent();
        ProfileEditor.SyntaxHighlighting = PowerShellSyntaxHighlighting.GetDefinition();
        ProfileEditor.TextChanged += (_, _) => ClearDraftMessage();
        ProfileEnabled.IsCheckedChanged += (_, _) => ClearDraftMessage();
        Closed += (_, _) => { _lifetime.Cancel(); _lifetime.Dispose(); };
    }

    internal RunspaceProfileWindow(MainWindowViewModel model) : this()
    {
        DataContext = model;
        Opened += async (_, _) => await LoadAsync(model);
    }

    private async Task LoadAsync(MainWindowViewModel model)
    {
        var token = _lifetime.Token;
        try
        {
            var profile = await model.LoadRunspaceProfileAsync(token);
            if (token.IsCancellationRequested) return;
            _reviewed = profile;
            ProfileEditor.Text = profile.ScriptText;
            ProfileEnabled.IsChecked = profile.Enabled;
            ProfileStatus.Text = DraftAdvice;
            SetEditing(true);
            ProfileEditor.TextArea.Focus();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!token.IsCancellationRequested) ProfileStatus.Text = $"Could not load the profile: {error.Message}";
        }
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_busy || _reviewed is not { } approved || DataContext is not MainWindowViewModel model) return;
        var text = ProfileEditor.Text;
        if (text.Length > RunspaceStartupProfile.MaximumScriptLength)
        {
            ProfileStatus.Text = "Use at most 32,768 characters in the runspace profile.";
            return;
        }
        var draft = approved with { ScriptText = text, Enabled = ProfileEnabled.IsChecked == true };
        var token = _lifetime.Token;
        _busy = true;
        SetEditing(false);
        try
        {
            var error = await model.SaveRunspaceProfileAsync(draft, token);
            if (token.IsCancellationRequested) return;
            if (error is null) Close(true);
            else ProfileStatus.Text = error;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            if (!token.IsCancellationRequested) ProfileStatus.Text = error.Message;
        }
        finally
        {
            _busy = false;
            if (!token.IsCancellationRequested) SetEditing(true);
        }
    }

    private void OnUseDefault(object? sender, RoutedEventArgs e)
    {
        if (_busy || _reviewed is null) return;
        ProfileEditor.Text = RunspaceStartupProfile.Default.ScriptText;
        ProfileEnabled.IsChecked = false;
    }

    private void SetEditing(bool editing)
    {
        ProfileEditor.IsReadOnly = !editing;
        ProfileEnabled.IsEnabled = DefaultProfileButton.IsEnabled = SaveProfileButton.IsEnabled = editing;
    }

    private void ClearDraftMessage()
    {
        if (!_busy && _reviewed is not null) ProfileStatus.Text = DraftAdvice;
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
