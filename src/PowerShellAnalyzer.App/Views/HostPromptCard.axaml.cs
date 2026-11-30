using System.Security;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class HostPromptCard : UserControl
{
    private HostPromptRequest? _shown;
    private bool _submitted;

    internal Func<HostPromptRequest, HostPromptResponse, bool>? SubmitPrompt { get; set; }
    internal Func<HostPromptRequest, Task<bool>>? StopPromptAsync { get; set; }

    public HostPromptCard()
    {
        InitializeComponent();
        HostPromptInput.MaxLength = HostPromptRequest.MaximumInputLength;
        AddHandler(KeyDownEvent, OnPromptKeyDown, RoutingStrategies.Tunnel);
        HostPromptChoices.SelectionChanged += (_, _) => UpdatePromptActions();
        DetachedFromVisualTree += (_, _) => ShowPrompt(null);
    }

    internal void ShowPrompt(HostPromptRequest? prompt)
    {
        _shown = prompt;
        _submitted = false;
        ClearInput();
        HostPromptChoices.IsDropDownOpen = false;
        HostPromptChoices.ItemsSource = prompt?.Choices;
        // An Enter key repeat from launching the script must never accept a default.
        HostPromptChoices.SelectedIndex = -1;
        HostPromptChoices.PlaceholderText = prompt?.DefaultChoice is { } suggested
            ? $"Default: {prompt.Choices[suggested].Label}"
            : "Select an option";
        PromptTitle.Text = prompt?.Title;
        PromptMessage.Text = prompt?.Message;
        PromptMessage.IsVisible = !string.IsNullOrWhiteSpace(prompt?.Message);
        var choice = prompt?.Kind == HostPromptKind.Choice;
        HostPromptChoices.IsVisible = choice;
        HostPromptInput.IsVisible = !choice;
        HostPromptInput.PasswordChar = prompt?.Kind == HostPromptKind.SecureText ? '\u25CF' : default;
        AutomationProperties.SetName(HostPromptInput, prompt?.Title ?? "PowerShell input");
        IsVisible = prompt is not null;
        UpdatePromptActions();
    }

    internal void FocusInput() => (_shown?.Kind == HostPromptKind.Choice ? (Control)HostPromptChoices : HostPromptInput).Focus();

    private void UpdatePromptActions()
    {
        HostPromptSend.IsEnabled = _shown is not null && !_submitted &&
            (_shown.Kind != HostPromptKind.Choice || HostPromptChoices.SelectedItem is HostPromptChoice);
        HostPromptStop.IsEnabled = _shown is not null && !_submitted;
    }

    private void OnPromptKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Enter &&
            (HostPromptInput.IsFocused || HostPromptChoices.IsFocused && !HostPromptChoices.IsDropDownOpen))
        {
            e.Handled = true;
            Send();
        }
    }

    private void OnSend(object? sender, RoutedEventArgs e) => Send();

    private void Send()
    {
        if (_shown is not { } prompt || !HostPromptSend.IsEnabled)
        {
            return;
        }

        if (prompt.Kind == HostPromptKind.SecureText)
        {
            using var secret = new SecureString();
            foreach (var character in HostPromptInput.Text ?? string.Empty)
            {
                secret.AppendChar(character);
            }
            ClearInput();
            _submitted = SubmitPrompt?.Invoke(prompt, new HostPromptResponse.Secret(secret)) == true;
        }
        else if (prompt.Kind == HostPromptKind.Choice && HostPromptChoices.SelectedItem is HostPromptChoice choice)
        {
            _submitted = SubmitPrompt?.Invoke(prompt, new HostPromptResponse.Choice(choice.Index)) == true;
        }
        else if (prompt.Kind == HostPromptKind.Text)
        {
            _submitted = SubmitPrompt?.Invoke(prompt, new HostPromptResponse.Line(HostPromptInput.Text ?? string.Empty)) == true;
            if (_submitted)
            {
                ClearInput();
            }
        }
        UpdatePromptActions();
    }

    private async void OnStop(object? sender, RoutedEventArgs e)
    {
        if (_shown is { } prompt && !_submitted && StopPromptAsync is { } stop)
        {
            ClearInput();
            _submitted = true;
            UpdatePromptActions();
            if (!await stop(prompt) && ReferenceEquals(_shown, prompt))
            {
                _submitted = false;
                UpdatePromptActions();
            }
        }
    }

    private void ClearInput()
    {
        HostPromptInput.Text = string.Empty;
        HostPromptInput.SelectionStart = HostPromptInput.SelectionEnd = 0;
        HostPromptInput.CaretIndex = 0;
        HostPromptInput.RevealPassword = false;
    }
}
