using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class HostPromptCard
{
    private sealed class CredentialEntry
    {
        private const string UserNameHint = @"Enter a user name, DOMAIN\user, or user@domain.";
        private readonly TextBlock _error;
        private readonly string _userNameHelp;

        public CredentialEntry(string label, string idPrefix, string suffix, string? help, bool required)
        {
            _userNameHelp = help ?? UserNameHint;
            UserName = CreateInput("User name", HostPromptRequest.MaximumUserNameLength);
            Password = CreateInput("Password (can be empty)", HostPromptRequest.MaximumInputLength);
            Password.PasswordChar = '\u25CF';

            SetFieldAutomation(UserName, $"{idPrefix}UserName{suffix}", $"{label} user name", _userNameHelp, required);
            SetFieldAutomation(Password, $"{idPrefix}Password{suffix}", $"{label} password",
                "Password can be empty.", false);

            var errorId = $"{idPrefix}Error{suffix}";
            _error = new TextBlock
            {
                Name = errorId, Text = UserNameHint, FontSize = 10.5, TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165)), IsVisible = false
            };
            AutomationProperties.SetAutomationId(_error, errorId);
            AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Polite);
            Panel = new StackPanel { Spacing = 2, Children = { UserName, _error, Password } };
            UserName.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty)
                {
                    SetError(false);
                }
            };
        }

        public TextBox UserName { get; }
        public TextBox Password { get; }
        public StackPanel Panel { get; }

        public void UpdateVisibility(bool usesInput)
        {
            Panel.IsVisible = usesInput;
            UserName.IsEnabled = Password.IsEnabled = usesInput;
            if (!usesInput)
            {
                ClearDraft();
            }
        }

        public bool Validate(bool usesInput)
        {
            var valid = !usesInput || HostPromptCredential.IsValidUserName(UserName.Text, validateSyntax: true);
            SetError(!valid);
            return valid;
        }

        public void FocusError()
        {
            UserName.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.Post(() =>
            {
                if (UserName.IsFocused && _error.IsEffectivelyVisible)
                {
                    // Scroll the error into view without asking the viewport to fit the entire credential row.
                    UserName.BringIntoView(new Avalonia.Rect(0, 0, UserName.Bounds.Width, UserName.Bounds.Height +
                        Panel.Spacing + _error.Bounds.Height));
                }
            }, DispatcherPriority.Loaded);
        }

        public HostPromptFieldValue.Credential ReadValue() =>
            new(UserName.Text ?? string.Empty, ReadStructuredSecret(Password));

        public void ClearPassword()
        {
            ClearTextBox(Password);
            Password.RevealPassword = false;
        }

        public void ClearDraft()
        {
            ClearTextBox(UserName);
            ClearPassword();
            SetError(false);
        }

        private void SetError(bool visible)
        {
            if (_error.IsVisible != visible)
            {
                _error.IsVisible = visible;
                AutomationProperties.SetHelpText(UserName, visible && _userNameHelp != UserNameHint
                    ? $"{UserNameHint} {_userNameHelp}" : visible ? UserNameHint : _userNameHelp);
            }
        }

        private static TextBox CreateInput(string placeholder, int maxLength)
        {
            var input = new TextBox
            {
                Text = string.Empty, MinWidth = 0, MaxLength = maxLength, IsUndoEnabled = false,
                PlaceholderText = placeholder
            };
            input.Classes.Add("workbench-input");
            return input;
        }
    }
}
