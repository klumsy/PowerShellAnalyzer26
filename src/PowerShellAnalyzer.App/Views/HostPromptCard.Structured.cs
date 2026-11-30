using System.Globalization;
using System.Security;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class HostPromptCard
{
    private const string EnterValue = "Enter value";
    private const string UseDefault = "Use default";
    private const string OmitValue = "Omit";
    private const string FalseValue = "False";
    private const string TrueValue = "True";

    private readonly List<StructuredRow> _structuredRows = [];

    private Control FirstStructuredInput => _structuredRows.Count == 0
        ? HostPromptStructuredScroll : _structuredRows[0].FirstControl;

    private void SetStructuredFields(IReadOnlyList<HostPromptField> fields)
    {
        HostPromptStructuredFields.Children.Clear();
        _structuredRows.Clear();
        HostPromptStructuredScroll.IsVisible = _shown?.Kind == HostPromptKind.Structured;
        HostPromptStructuredScroll.ScrollToHome();

        for (var index = 0; index < fields.Count; index++)
        {
            AddStructuredField(fields[index], index);
        }
    }

    private void AddStructuredField(HostPromptField field, int index)
    {
        var suffix = index.ToString(CultureInfo.InvariantCulture);
        var label = string.IsNullOrWhiteSpace(field.Label) ? field.Name : field.Label;
        var help = string.IsNullOrWhiteSpace(field.Help) ? null : field.Help;
        var isBoolean = field.Kind == HostPromptFieldKind.Boolean;
        var isSecret = field.Kind == HostPromptFieldKind.SecureText;
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(2, GridUnitType.Star)) { MaxWidth = 142 },
                new ColumnDefinition(new GridLength(3, GridUnitType.Star))
            },
            RowDefinitions = new RowDefinitions(help is null ? "Auto" : "Auto,Auto"),
            ColumnSpacing = 6,
            RowSpacing = 2
        };
        var heading = new TextBlock
        {
            Text = field.IsRequired ? $"{label} *" : label,
            FontSize = 11, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0)
        };
        ToolTip.SetTip(heading, WrappedTip(field.IsRequired ? $"{label} (required)" : label));
        row.Children.Add(heading);

        var entry = new StackPanel { Spacing = 2 };
        Grid.SetColumn(entry, 1);
        row.Children.Add(entry);
        if (help is not null)
        {
            var helpText = new TextBlock
            {
                Text = help, FontSize = 10.5, Opacity = 0.8, TextWrapping = TextWrapping.Wrap,
                MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTip.SetTip(helpText, WrappedTip(help));
            Grid.SetRow(helpText, 1);
            Grid.SetColumnSpan(helpText, 2);
            row.Children.Add(helpText);
        }

        ComboBox? choice = null;
        if (isBoolean || field.HasDefault || !field.IsRequired)
        {
            List<string> options = isBoolean ? [FalseValue, TrueValue] : [EnterValue];
            if (field.HasDefault)
            {
                options.Add(UseDefault);
            }
            else if (!field.IsRequired)
            {
                options.Add(OmitValue);
            }

            choice = new ComboBox
            {
                ItemsSource = options, SelectedIndex = isBoolean ? -1 : 0,
                PlaceholderText = "Choose True or False", FontSize = 11,
                Padding = new Thickness(4, 1), MinWidth = 0, MaxDropDownHeight = 136,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            choice.Classes.Add("workbench-input");
            SetFieldAutomation(choice, $"HostPromptFieldChoice{suffix}", isBoolean ? label : $"{label} response mode",
                help, field.IsRequired);
            entry.Children.Add(choice);
        }

        TextBox? input = null;
        IntegerFeedback? integerFeedback = null;
        CredentialEntry? credential = null;
        if (field.Kind == HostPromptFieldKind.Credential)
        {
            credential = new CredentialEntry(label, suffix, help, field.IsRequired);
            entry.Children.Add(credential.Panel);
        }
        else if (!isBoolean)
        {
            var inputHint = field.Kind switch
            {
                HostPromptFieldKind.Int32 => "Whole number",
                HostPromptFieldKind.SecureText => "Enter secure text",
                _ => null
            };
            input = new TextBox
            {
                Text = string.Empty, MinWidth = 0, MaxLength = HostPromptRequest.MaximumInputLength,
                IsUndoEnabled = false, PasswordChar = isSecret ? '\u25CF' : default, PlaceholderText = inputHint
            };
            input.Classes.Add("workbench-input");
            var inputHelp = help ?? (field.Kind == HostPromptFieldKind.Int32 ? "Enter a 32-bit whole number." : inputHint);
            SetFieldAutomation(input, $"HostPromptFieldInput{suffix}", label, inputHelp, field.IsRequired);
            if (field.Kind == HostPromptFieldKind.Int32)
            {
                integerFeedback = new IntegerFeedback(input, $"HostPromptFieldError{suffix}", inputHelp!);
            }
            entry.Children.Add((Control?)integerFeedback?.Panel ?? input);
        }

        var structuredRow = new StructuredRow(choice, input, isSecret, integerFeedback, credential);
        _structuredRows.Add(structuredRow);
        if (choice is not null)
        {
            choice.SelectionChanged += (_, _) =>
            {
                structuredRow.UpdateInputVisibility();
                UpdatePromptActions();
            };
        }
        HostPromptStructuredFields.Children.Add(row);
    }

    private static TextBlock WrappedTip(string text) => new()
    {
        Text = text, MaxWidth = 240, TextWrapping = TextWrapping.Wrap
    };

    private static void SetFieldAutomation(Control control, string id, string name, string? help, bool required)
    {
        control.Name = id;
        AutomationProperties.SetAutomationId(control, id);
        AutomationProperties.SetName(control, name);
        AutomationProperties.SetIsRequiredForForm(control, required);
        if (help is not null)
        {
            AutomationProperties.SetHelpText(control, help);
        }
    }

    private bool AdvanceStructuredInput()
    {
        for (var index = 0; index < _structuredRows.Count; index++)
        {
            var row = _structuredRows[index];
            if (row.Credential is { UserName.IsFocused: true } credential)
            {
                credential.Password.Focus(NavigationMethod.Tab);
                return true;
            }
            if (row.Input is not { IsFocused: true } && row.Credential is not { Password.IsFocused: true })
            {
                continue;
            }

            var next = index + 1 < _structuredRows.Count ? _structuredRows[index + 1].FirstControl :
                HostPromptSend.IsEnabled ? HostPromptSend : _structuredRows.FirstOrDefault(row => !row.HasAnswer)?.FirstControl;
            next?.Focus(NavigationMethod.Tab);
            return true;
        }
        return false;
    }

    private void SendStructuredPrompt(HostPromptRequest prompt)
    {
        HostPromptStructuredError.IsVisible = false;
        StructuredRow? firstInvalid = null;
        foreach (var row in _structuredRows)
        {
            if (!row.Validate())
            {
                firstInvalid ??= row;
            }
        }
        if (firstInvalid is not null)
        {
            firstInvalid.FocusError();
            return;
        }

        var values = new HostPromptFieldValue[_structuredRows.Count];
        try
        {
            for (var index = 0; index < _structuredRows.Count; index++)
            {
                var row = _structuredRows[index];
                values[index] = row.ReadValue();
                row.ClearSecret();
            }

            var submitted = SubmitPrompt?.Invoke(prompt, new HostPromptResponse.Fields(values)) == true;
            if (!ReferenceEquals(_shown, prompt))
            {
                return;
            }

            _submitted = submitted;
            if (submitted)
            {
                // Leave focus inside the card so the workspace can restore it on dismissal.
                if (HostPromptSend.IsFocused)
                {
                    FocusInput();
                }
                ClearStructuredDraft();
            }
            else
            {
                HostPromptStructuredError.IsVisible = true;
            }
        }
        finally
        {
            // The broker copies secure answers synchronously; the card owns these originals.
            foreach (var value in values)
            {
                (value switch
                {
                    HostPromptFieldValue.Secret secret => secret.Value,
                    HostPromptFieldValue.Credential credential => credential.Password,
                    _ => null
                })?.Dispose();
            }
        }
    }

    private void ClearStructuredDraft()
    {
        HostPromptStructuredError.IsVisible = false;
        foreach (var row in _structuredRows)
        {
            row.Reset();
        }
    }

    private static SecureString ReadStructuredSecret(TextBox input)
    {
        var secret = new SecureString();
        try
        {
            foreach (var character in input.Text ?? string.Empty)
            {
                secret.AppendChar(character);
            }
            return secret;
        }
        catch
        {
            secret.Dispose();
            throw;
        }
    }

    private sealed record StructuredRow(ComboBox? Choice, TextBox? Input, bool IsSecret, IntegerFeedback? Number,
        CredentialEntry? Credential)
    {
        private bool HasTextEntry => Input is not null || Credential is not null;
        public Control FirstControl => (Control?)Choice ?? Credential?.UserName ?? Input!;
        public bool HasAnswer => HasTextEntry || Choice?.SelectedIndex >= 0;
        public bool UsesInput => Choice?.SelectedItem is not (UseDefault or OmitValue);

        public void UpdateInputVisibility()
        {
            Credential?.UpdateVisibility(UsesInput);
            if (Input is not { } input)
            {
                return;
            }

            input.IsVisible = UsesInput;
            if (Number is { } number)
            {
                number.Panel.IsVisible = input.IsVisible;
                number.ClearError();
            }
            if (IsSecret && !input.IsVisible)
            {
                ClearTextBox(input);
            }
        }

        public HostPromptFieldValue ReadValue() => Choice?.SelectedItem switch
        {
            UseDefault => new HostPromptFieldValue.Default(),
            OmitValue => new HostPromptFieldValue.Omit(),
            FalseValue => new HostPromptFieldValue.Boolean(false),
            TrueValue => new HostPromptFieldValue.Boolean(true),
            _ when Credential is { } credential => credential.ReadValue(),
            _ when IsSecret => new HostPromptFieldValue.Secret(ReadStructuredSecret(Input!)),
            _ => new HostPromptFieldValue.Text(Input?.Text ?? string.Empty)
        };

        public bool Validate() => Number?.Validate(UsesInput) ?? Credential?.Validate(UsesInput) ?? true;

        public void FocusError()
        {
            Number?.FocusError();
            Credential?.FocusError();
        }

        public void ClearSecret()
        {
            Credential?.ClearPassword();
            if (IsSecret && Input is { } input)
            {
                ClearTextBox(input);
            }
        }

        public void Reset()
        {
            if (Choice is not null)
            {
                Choice.IsDropDownOpen = false;
                Choice.SelectedIndex = HasTextEntry ? 0 : -1;
            }
            if (Input is not null)
            {
                ClearTextBox(Input);
            }
            Number?.ClearError();
            Credential?.ClearDraft();
        }
    }

    private sealed class IntegerFeedback
    {
        private const string InvalidInteger = "Enter a whole number from -2147483648 to 2147483647.";
        private readonly TextBox _input;
        private readonly TextBlock _error;
        private readonly string _help;

        public IntegerFeedback(TextBox input, string id, string help)
        {
            _input = input;
            _help = help;
            _error = new TextBlock
            {
                Name = id, Text = InvalidInteger, FontSize = 10.5, TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165)), IsVisible = false
            };
            AutomationProperties.SetAutomationId(_error, id);
            AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Polite);
            Panel = new StackPanel { Spacing = 2, Children = { input, _error } };
            _input.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty)
                {
                    ClearError();
                }
            };
        }

        public StackPanel Panel { get; }

        public bool Validate(bool usesInput)
        {
            var valid = !usesInput || (_input.Text is { Length: <= HostPromptRequest.MaximumInputLength } text &&
                !text.AsSpan().ContainsAny('\r', '\n', '\0') &&
                int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _));
            _error.IsVisible = !valid;
            AutomationProperties.SetHelpText(_input, valid ? _help : $"{InvalidInteger} {_help}");
            return valid;
        }

        public void ClearError()
        {
            if (_error.IsVisible)
            {
                _error.IsVisible = false;
                AutomationProperties.SetHelpText(_input, _help);
            }
        }

        public void FocusError()
        {
            _input.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.Post(() =>
            {
                if (_input.IsFocused && _error.IsEffectivelyVisible)
                {
                    Panel.BringIntoView();
                }
            }, DispatcherPriority.Loaded);
        }
    }
}
