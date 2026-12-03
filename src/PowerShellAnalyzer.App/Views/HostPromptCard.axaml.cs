using System.Globalization;
using System.Security;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class HostPromptCard : UserControl
{
    private readonly HashSet<PhysicalKey> _heldEnterKeys = [];
    private Window? _keyboardWindow;
    private KeyEventArgs? _repeatedEnter;
    private HostPromptRequest? _shown;
    private bool _submitted;

    internal Func<HostPromptRequest, HostPromptResponse, bool>? SubmitPrompt { get; set; }
    internal Func<HostPromptRequest, Task<bool>>? StopPromptAsync { get; set; }

    public HostPromptCard()
    {
        InitializeComponent();
        HostPromptInput.MaxLength = HostPromptRequest.MaximumInputLength;
        HostCredentialUserName.MaxLength = HostPromptRequest.MaximumUserNameLength;
        AddHandler(KeyDownEvent, OnPromptKeyDown, RoutingStrategies.Tunnel);
        HostPromptChoices.SelectionChanged += (_, _) => UpdatePromptActions();
        AttachedToVisualTree += (_, _) => AttachEnterTracking();
        DetachedFromVisualTree += (_, _) =>
        {
            DetachEnterTracking();
            ShowPrompt(null);
        };
    }

    internal void ShowPrompt(HostPromptRequest? prompt)
    {
        _shown = prompt;
        _submitted = false;
        var searchable = UsesSearchableChoices(prompt);
        ClearDraft();
        HostPromptChoices.IsDropDownOpen = false;
        HostPromptChoices.ItemsSource = searchable ? null : prompt?.Choices;
        // A suggested default is not a selection.
        HostPromptChoices.SelectedIndex = -1;
        HostPromptChoices.PlaceholderText = prompt?.DefaultChoice is { } suggested
            ? $"Default: {prompt.Choices[suggested].Label}"
            : "Select an option";
        PromptTitle.Text = prompt?.Title;
        var choice = prompt?.Kind == HostPromptKind.Choice;
        var credential = prompt?.Kind == HostPromptKind.Credential;
        var structured = prompt?.Kind == HostPromptKind.Structured;
        var multiple = prompt?.Kind == HostPromptKind.MultipleChoice;
        var raw = prompt?.Kind == HostPromptKind.RawKey;
        var credentialDetails = credential ? prompt?.Credential : null;
        PromptMessage.Text = FormatPromptDetail(prompt?.Message, credentialDetails?.TargetName);
        PromptMessage.IsVisible = !string.IsNullOrWhiteSpace(PromptMessage.Text);
        HostPromptChoices.IsVisible = choice;
        HostPromptInput.IsVisible = !choice && !structured && !multiple && !raw;
        HostPromptInput.PasswordChar = credential || prompt?.Kind == HostPromptKind.SecureText ? '\u25CF' : default;
        AutomationProperties.SetName(HostPromptInput, credential ? "Password" : prompt?.Title ?? "PowerShell input");
        HostCredentialUserName.IsVisible = CredentialUserNameLabel.IsVisible = CredentialPasswordLabel.IsVisible = credential;
        HostCredentialUserName.IsReadOnly = credentialDetails?.IsUserNameReadOnly == true;
        HostCredentialUserName.Text = credentialDetails?.UserName ?? string.Empty;

        SetStructuredFields(structured ? prompt!.Fields : []);
        SetMultipleChoices(multiple && !searchable ? prompt : null);
        SetSearchableChoices(searchable ? prompt : null);
        SetRawKeyInput(prompt?.RawKey);
        PromptFields.IsVisible = !structured && !multiple && !raw && !searchable;
        HostPromptSend.IsVisible = !raw;

        // Keep actions below multi-field prompts, outside the structured field scroller.
        Grid.SetColumnSpan(PromptFields, credential ? 3 : 1);
        Grid.SetRow(HostPromptSend, credential || structured || multiple || searchable ? 1 : 0);
        Grid.SetRow(HostPromptStop, credential || structured || multiple || searchable ? 1 : 0);
        PromptEntry.RowSpacing = credential || structured || multiple || searchable ? 3 : 0;
        IsVisible = prompt is not null;
        UpdatePromptActions();
    }

    private static string? FormatPromptDetail(string? message, string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return message;
        }

        // Keep the untrusted target on the same logical line as its attribution.
        var displayTarget = string.Concat(target.Select(character => char.IsControl(character) ||
            char.GetUnicodeCategory(character) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            ? ' ' : character));
        var context = $"Script-supplied target: {displayTarget}";
        return string.IsNullOrWhiteSpace(message) ? context : $"{context}\n{message}";
    }

    internal void FocusInput()
    {
        Control input = _choiceSearchDraft is not null ? HostChoiceSearchQuery : _shown?.Kind switch
        {
            HostPromptKind.Structured => FirstStructuredInput,
            HostPromptKind.Choice => HostPromptChoices,
            HostPromptKind.MultipleChoice => _multipleChoiceChecks.FirstOrDefault() as Control ?? HostPromptSend,
            HostPromptKind.RawKey => HostRawKeyInput,
            HostPromptKind.Credential when string.IsNullOrWhiteSpace(HostCredentialUserName.Text) => HostCredentialUserName,
            _ => HostPromptInput
        };
        input.Focus();
    }

    private void UpdatePromptActions()
    {
        HostPromptSend.IsEnabled = !_submitted && (_shown?.Kind switch
        {
            HostPromptKind.Choice => _choiceSearchDraft is { } search
                ? search.Picked.Count != 0 : HostPromptChoices.SelectedItem is HostPromptChoice,
            HostPromptKind.Structured => _structuredRows.All(row => row.HasAnswer),
            HostPromptKind.RawKey => false,
            null => false,
            _ => true
        });
        HostPromptStop.IsEnabled = _shown is not null && !_submitted;
        if (_choiceSearchDraft is not null) UpdateChoiceSearchActions();
        else UpdateMultipleChoiceActions();
    }

    private void AttachEnterTracking()
    {
        if (TopLevel.GetTopLevel(this) is not Window window)
        {
            return;
        }

        // Launch, prompt focus, and key release can each happen on different controls.
        _keyboardWindow = window;
        window.AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.Activated += OnWindowActivated;
        window.Deactivated += OnWindowDeactivated;
        UpdateRawKeyBindings();
    }

    private void DetachEnterTracking()
    {
        if (_keyboardWindow is { } window)
        {
            window.RemoveHandler(KeyDownEvent, OnWindowKeyDown);
            window.RemoveHandler(KeyUpEvent, OnWindowKeyUp);
            window.Activated -= OnWindowActivated;
            window.Deactivated -= OnWindowDeactivated;
            _keyboardWindow = null;
        }
        ResetEnterTracking();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _repeatedEnter = _heldEnterKeys.Add(e.PhysicalKey) ? null : e;
        }
        if (!e.Handled) RouteRawKeyDown(e);
    }

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        RouteRawKeyUp(e);
        if (e.Key == Key.Enter)
        {
            _heldEnterKeys.Remove(e.PhysicalKey);
            _repeatedEnter = null;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => ResetEnterTracking();
    private void OnWindowActivated(object? sender, EventArgs e) => UpdateRawKeyBindings();

    private void ResetEnterTracking()
    {
        _heldEnterKeys.Clear();
        _repeatedEnter = null;
        _heldRawKeys.Clear();
        ResetRawKeyCapture();
        UpdateRawKeyBindings();
    }

    private void OnPromptKeyDown(object? sender, KeyEventArgs e)
    {
        var multiple = _shown?.Kind == HostPromptKind.MultipleChoice;
        if (_choiceSearchDraft is not null && NavigateChoiceSearch(e)) return;
        if (multiple && NavigateMultipleChoices(e)) return;
        if (e.Key != Key.Enter)
        {
            return;
        }

        if (ReferenceEquals(e, _repeatedEnter))
        {
            e.Handled = true;
            return;
        }

        if ((multiple || _choiceSearchDraft is not null) && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            e.Handled = true;
            Send();
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (_choiceSearchDraft is not null && HandleChoiceSearchEnter())
        {
            e.Handled = true;
            return;
        }

        if (_shown?.Kind == HostPromptKind.Structured)
        {
            // Selectors and focused action buttons keep their native Enter behavior.
            e.Handled = AdvanceStructuredInput();
            return;
        }

        if (multiple && _multipleChoiceChecks.Any(check => check.IsFocused))
        {
            e.Handled = true;
            HostPromptSend.Focus();
            return;
        }

        if (_shown?.Kind == HostPromptKind.Credential && HostCredentialUserName.IsFocused)
        {
            e.Handled = true;
            HostPromptInput.Focus();
            return;
        }

        if (HostPromptSend.IsEnabled &&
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

        if (_choiceSearchDraft is { } search)
        {
            HostPromptResponse response = prompt.Kind == HostPromptKind.MultipleChoice
                ? new HostPromptResponse.MultipleChoice(search.Picked.ToArray())
                : new HostPromptResponse.Choice(search.Picked.Single());
            _submitted = SubmitPrompt?.Invoke(prompt, response) == true;
        }
        else if (prompt.Kind == HostPromptKind.Structured)
        {
            SendStructuredPrompt(prompt);
        }
        else if (prompt.Kind is HostPromptKind.SecureText or HostPromptKind.Credential)
        {
            using var secret = new SecureString();
            foreach (var character in HostPromptInput.Text ?? string.Empty)
            {
                secret.AppendChar(character);
            }
            ClearInput();
            HostPromptResponse response = prompt.Kind == HostPromptKind.Credential
                ? new HostPromptResponse.Credential(HostCredentialUserName.Text ?? string.Empty, secret)
                : new HostPromptResponse.Secret(secret);
            var submitted = SubmitPrompt?.Invoke(prompt, response) == true;
            if (!ReferenceEquals(_shown, prompt))
            {
                return;
            }
            _submitted = submitted;
            if (prompt.Kind == HostPromptKind.Credential)
            {
                CredentialError.IsVisible = !submitted;
                if (submitted)
                {
                    ClearTextBox(HostCredentialUserName);
                }
            }
        }
        else if (prompt.Kind == HostPromptKind.Choice && HostPromptChoices.SelectedItem is HostPromptChoice choice)
        {
            _submitted = SubmitPrompt?.Invoke(prompt, new HostPromptResponse.Choice(choice.Index)) == true;
        }
        else if (prompt.Kind == HostPromptKind.MultipleChoice && _multipleChoiceDraft is { } multiple)
        {
            _submitted = SubmitPrompt?.Invoke(prompt, new HostPromptResponse.MultipleChoice(multiple.Selected.ToArray())) == true;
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
            // Keep focus inside the card when its Cancel button is about to become disabled.
            // The workspace can then restore the REPL unless the user moves focus elsewhere.
            if (HostPromptStop.IsFocused)
            {
                FocusInput();
            }
            ClearDraft();
            _submitted = true;
            UpdatePromptActions();
            if (!await stop(prompt) && ReferenceEquals(_shown, prompt))
            {
                if (prompt.Credential is { IsUserNameReadOnly: true } credential)
                {
                    HostCredentialUserName.Text = credential.UserName;
                }
                _submitted = false;
                UpdatePromptActions();
            }
        }
    }

    private void ClearDraft()
    {
        ClearInput();
        ClearTextBox(HostCredentialUserName);
        CredentialError.IsVisible = false;
        ClearStructuredDraft();
    }

    private void ClearInput()
    {
        ClearTextBox(HostPromptInput);
        HostPromptInput.RevealPassword = false;
    }

    private static void ClearTextBox(TextBox textBox)
    {
        textBox.Text = string.Empty;
        textBox.SelectionStart = textBox.SelectionEnd = 0;
        textBox.CaretIndex = 0;
    }
}
