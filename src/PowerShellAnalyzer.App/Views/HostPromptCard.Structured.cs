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
        var isBoolean = !field.IsCollection && field.Kind == HostPromptFieldKind.Boolean;
        var hasChoice = isBoolean || field.HasDefault || !field.IsRequired;
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(2, GridUnitType.Star)) { MaxWidth = 142 },
                new ColumnDefinition(new GridLength(3, GridUnitType.Star))
            },
            RowDefinitions = new RowDefinitions((field.IsCollection, help is not null) switch
            {
                (true, true) => "Auto,Auto,Auto",
                (false, false) => "Auto",
                _ => "Auto,Auto"
            }),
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
        if (field.IsCollection && !hasChoice)
        {
            Grid.SetColumnSpan(heading, 2);
        }
        row.Children.Add(heading);

        var entry = new StackPanel { Spacing = 2 };
        if (field.IsCollection)
        {
            Grid.SetRow(entry, 1);
            Grid.SetColumnSpan(entry, 2);
        }
        else
        {
            Grid.SetColumn(entry, 1);
        }
        if (help is not null)
        {
            var helpText = new TextBlock
            {
                Text = help, FontSize = 10.5, Opacity = 0.8, TextWrapping = TextWrapping.Wrap,
                MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTip.SetTip(helpText, WrappedTip(help));
            Grid.SetRow(helpText, field.IsCollection ? 2 : 1);
            Grid.SetColumnSpan(helpText, 2);
            row.Children.Add(helpText);
        }

        ComboBox? choice = null;
        if (hasChoice)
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

            choice = CreateStructuredChoice(options, isBoolean, $"HostPromptFieldChoice{suffix}",
                isBoolean ? label : $"{label} response mode",
                help, field.IsRequired);
            if (field.IsCollection)
            {
                Grid.SetColumn(choice, 1);
                row.Children.Add(choice);
            }
            else
            {
                entry.Children.Add(choice);
            }
        }

        var collection = field.IsCollection ? new CollectionEntry(field.Kind, label, suffix, help, UpdatePromptActions) : null;
        var scalar = collection is null
            ? CreateStructuredValueEntry(field.Kind, label, "HostPromptField", suffix, help, field.IsRequired,
                isBoolean ? choice : null)
            : null;
        var editor = (Control?)collection?.Panel ?? scalar?.Editor;
        if (!isBoolean && editor is not null)
        {
            entry.Children.Add(editor);
        }
        row.Children.Add(entry);

        var structuredRow = new StructuredRow(choice, scalar, collection);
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

    private static ComboBox CreateStructuredChoice(IReadOnlyList<string> options, bool isBoolean, string id,
        string label, string? help, bool required)
    {
        var choice = new ComboBox
        {
            ItemsSource = options, SelectedIndex = isBoolean ? -1 : 0,
            PlaceholderText = isBoolean ? "Choose True or False" : null, FontSize = 11,
            Padding = new Thickness(4, 1), MinWidth = 0, MaxDropDownHeight = 136,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        choice.Classes.Add("workbench-input");
        SetFieldAutomation(choice, id, label, help, required);
        return choice;
    }

    private static StructuredValueEntry CreateStructuredValueEntry(HostPromptFieldKind kind, string label,
        string idPrefix, string suffix, string? help, bool required, ComboBox? booleanChoice = null)
    {
        var isSecret = kind == HostPromptFieldKind.SecureText;
        TextBox? input = null;
        IntegerFeedback? integerFeedback = null;
        CredentialEntry? credential = null;
        if (kind == HostPromptFieldKind.Boolean)
        {
            booleanChoice ??= CreateStructuredChoice([FalseValue, TrueValue], true, $"{idPrefix}Choice{suffix}",
                label, help, required);
        }
        else if (kind == HostPromptFieldKind.Credential)
        {
            credential = new CredentialEntry(label, idPrefix, suffix, help, required);
        }
        else
        {
            var inputHint = kind switch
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
            var inputHelp = help ?? (kind == HostPromptFieldKind.Int32 ? "Enter a 32-bit whole number." : inputHint);
            SetFieldAutomation(input, $"{idPrefix}Input{suffix}", label, inputHelp, required);
            if (kind == HostPromptFieldKind.Int32)
            {
                integerFeedback = new IntegerFeedback(input, $"{idPrefix}Error{suffix}", inputHelp!);
            }
        }

        return new StructuredValueEntry(booleanChoice, input, isSecret, integerFeedback, credential);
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
            if (row.Scalar is { } scalar && scalar.AdvanceCredential())
            {
                return true;
            }
            var collectionAdvance = row.Collection?.AdvanceInput();
            if (collectionAdvance == CollectionAdvance.Moved)
            {
                return true;
            }
            if (!(row.Scalar?.IsTextEndFocused ?? collectionAdvance == CollectionAdvance.Leave))
            {
                continue;
            }

            var next = index + 1 < _structuredRows.Count ? _structuredRows[index + 1].FirstControl :
                HostPromptSend.IsEnabled ? HostPromptSend :
                    _structuredRows.Select(candidate => candidate.UnansweredControl).FirstOrDefault(control => control is not null);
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
                DisposeStructuredValue(value);
            }
        }
    }

    private static void DisposeStructuredValue(HostPromptFieldValue? value)
    {
        switch (value)
        {
            case HostPromptFieldValue.Secret secret:
                secret.Value.Dispose();
                break;
            case HostPromptFieldValue.Credential credential:
                credential.Password.Dispose();
                break;
            case HostPromptFieldValue.Items items:
                foreach (var item in items.Values)
                {
                    DisposeStructuredValue(item);
                }
                break;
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

    private sealed record StructuredRow(ComboBox? Choice, StructuredValueEntry? Scalar, CollectionEntry? Collection)
    {
        public Control FirstControl => (Control?)Choice ?? Collection?.FirstControl ?? Scalar!.FirstControl;
        public Control? UnansweredControl => !UsesInput ? null : Collection?.UnansweredControl ?? Scalar?.UnansweredControl;
        public bool HasAnswer => UnansweredControl is null;
        private bool UsesInput => Choice?.SelectedItem is not (UseDefault or OmitValue);

        public void UpdateInputVisibility()
        {
            Collection?.SetInputMode(UsesInput, Choice);
            Scalar?.UpdateInputVisibility(UsesInput);
        }

        public HostPromptFieldValue ReadValue() => Choice?.SelectedItem switch
        {
            UseDefault => new HostPromptFieldValue.Default(),
            OmitValue => new HostPromptFieldValue.Omit(),
            _ => Collection?.ReadValue() ?? Scalar!.ReadValue()
        };

        public bool Validate() => !UsesInput || (Collection?.Validate() ?? Scalar!.Validate(true));

        public void FocusError()
        {
            Collection?.FocusError();
            Scalar?.FocusError();
        }

        public void ClearSecret()
        {
            Collection?.ClearSecrets();
            Scalar?.ClearSecret();
        }

        public void Reset()
        {
            if (Choice is not null)
            {
                Choice.IsDropDownOpen = false;
                Choice.SelectedIndex = Scalar?.BooleanChoice is not null ? -1 : 0;
            }
            Collection?.Clear();
            Scalar?.ClearDraft();
        }
    }

    private sealed record StructuredValueEntry(ComboBox? BooleanChoice, TextBox? Input, bool IsSecret,
        IntegerFeedback? Number, CredentialEntry? Credential)
    {
        public Control Editor => (Control?)BooleanChoice ?? Credential?.Panel ?? (Control?)Number?.Panel ?? Input!;
        public Control FirstControl => (Control?)BooleanChoice ?? Credential?.UserName ?? Input!;
        public Control? UnansweredControl => BooleanChoice is { SelectedItem: not (FalseValue or TrueValue) } ? BooleanChoice : null;
        public bool IsTextEndFocused => Input is { IsFocused: true } || Credential is { Password.IsFocused: true };

        public bool AdvanceCredential()
        {
            if (Credential is not { UserName.IsFocused: true } credential)
            {
                return false;
            }
            credential.Password.Focus(NavigationMethod.Tab);
            return true;
        }

        public void UpdateInputVisibility(bool usesInput)
        {
            Credential?.UpdateVisibility(usesInput);
            if (Input is not { } input)
            {
                return;
            }

            input.IsVisible = usesInput;
            if (Number is { } number)
            {
                number.Panel.IsVisible = input.IsVisible;
                number.ClearError();
            }
            if (IsSecret && !input.IsVisible)
            {
                ClearSecret();
            }
        }

        public HostPromptFieldValue ReadValue() => BooleanChoice?.SelectedItem switch
        {
            FalseValue => new HostPromptFieldValue.Boolean(false),
            TrueValue => new HostPromptFieldValue.Boolean(true),
            _ when Credential is { } credential => credential.ReadValue(),
            _ when IsSecret => new HostPromptFieldValue.Secret(ReadStructuredSecret(Input!)),
            _ => new HostPromptFieldValue.Text(Input?.Text ?? string.Empty)
        };

        public bool Validate(bool usesInput) => Number?.Validate(usesInput) ??
            Credential?.Validate(usesInput) ?? UnansweredControl is null;

        public void FocusError()
        {
            Number?.FocusError();
            Credential?.FocusError();
            UnansweredControl?.Focus(NavigationMethod.Tab);
        }

        public void ClearSecret()
        {
            Credential?.ClearPassword();
            if (IsSecret && Input is { } input)
            {
                ClearTextBox(input);
                input.RevealPassword = false;
            }
        }

        public void ClearDraft()
        {
            if (BooleanChoice is not null)
            {
                BooleanChoice.IsDropDownOpen = false;
                BooleanChoice.SelectedIndex = -1;
            }
            if (Input is not null)
            {
                ClearTextBox(Input);
                Input.RevealPassword = false;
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
