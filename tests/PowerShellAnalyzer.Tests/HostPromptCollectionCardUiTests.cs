using System.Security;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class HostPromptCollectionCardUiTests
{
    [AvaloniaFact]
    public void FreshEnterAddsLocallyAndTabStillReachesActionsAtTheItemLimit()
    {
        var (window, card) = OpenCard(HostPromptFieldKind.Text);
        try
        {
            var add = Find<Button>(card, "HostPromptFieldAdd0");
            var send = card.FindControl<Button>("HostPromptSend")!;
            var cancel = card.FindControl<Button>("HostPromptStop")!;
            Assert.True(add.IsFocused);
            Assert.True(send.IsEnabled);
            Assert.DoesNotContain(card.GetVisualDescendants().OfType<TextBox>(), IsItemInput);

            Press(window, Key.Enter, PhysicalKey.Enter);
            var first = Find<TextBox>(card, "HostPromptFieldItemInput0_0");
            Assert.True(first.IsFocused);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.True(add.IsFocused);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.True(add.IsFocused);
            Assert.Single(card.GetVisualDescendants().OfType<TextBox>(), IsItemInput);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.True(Find<TextBox>(card, "HostPromptFieldItemInput0_1").IsFocused);

            for (var i = 2; i < HostPromptRequest.MaximumCollectionItems; i++)
            {
                Click(add);
            }
            Assert.False(add.IsEnabled);
            Click(add);
            Assert.Equal(HostPromptRequest.MaximumCollectionItems,
                card.GetVisualDescendants().OfType<TextBox>().Count(IsItemInput));
            var lastId = $"0_{HostPromptRequest.MaximumCollectionItems - 1}";
            var last = Find<TextBox>(card, $"HostPromptFieldItemInput{lastId}");
            var remove = Find<Button>(card, $"HostPromptFieldItemRemove{lastId}");
            Assert.True(last.IsFocused);
            Press(window, Key.Tab, PhysicalKey.Tab);
            Assert.True(remove.IsFocused);
            Press(window, Key.Tab, PhysicalKey.Tab);
            Assert.True(send.IsFocused);
            Press(window, Key.Tab, PhysicalKey.Tab);
            Assert.True(cancel.IsFocused);

            Click(remove);
            Assert.True(add.IsEnabled);
            Assert.True(add.IsFocused);
            Assert.DoesNotContain(last, card.GetVisualDescendants());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CredentialRowsStayMaskedAndValidationPreservesDraftsUntilSubmission()
    {
        var (window, card) = OpenCard(HostPromptFieldKind.Credential, HostPromptFieldKind.Int32);
        SecureString? answerPassword = null;
        SecureString? brokerCopy = null;
        try
        {
            var send = card.FindControl<Button>("HostPromptSend")!;
            var credentialAdd = Find<Button>(card, "HostPromptFieldAdd0");
            Click(credentialAdd);
            var removedName = Find<TextBox>(card, "HostPromptFieldItemUserName0_0");
            var removedPassword = Find<TextBox>(card, "HostPromptFieldItemPassword0_0");
            removedName.Text = "Removed.User";
            removedPassword.Text = "removed-only";
            Click(Find<Button>(card, "HostPromptFieldItemRemove0_0"));
            Assert.Empty(removedName.Text!);
            Assert.Empty(removedPassword.Text!);

            Click(credentialAdd);
            var name = Find<TextBox>(card, "HostPromptFieldItemUserName0_1");
            var password = Find<TextBox>(card, "HostPromptFieldItemPassword0_1");
            Assert.True(name.IsFocused);
            window.KeyTextInput(@"LAB\Reader");
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.True(password.IsFocused);
            window.KeyTextInput("synthetic-only");
            password.SelectAll();
            Assert.NotEqual(default, password.PasswordChar);
            Assert.False(password.RevealPassword);
            Assert.False(password.CanCopy);
            Assert.False(password.CanCut);
            Assert.False(password.IsUndoEnabled);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.True(credentialAdd.IsFocused);

            Click(Find<Button>(card, "HostPromptFieldAdd1"));
            var integer = Find<TextBox>(card, "HostPromptFieldItemInput1_0");
            integer.Text = "2147483648";
            Click(send);
            var error = Find<TextBlock>(card, "HostPromptFieldItemError1_0");
            Assert.True(error.IsEffectivelyVisible);
            Assert.True(integer.IsFocused);
            Assert.Equal("synthetic-only".Length, password.Text?.Length);

            card.SubmitPrompt = (_, response) =>
            {
                var fields = Assert.IsType<HostPromptResponse.Fields>(response).Values;
                var credential = Assert.IsType<HostPromptFieldValue.Credential>(
                    Assert.Single(Assert.IsType<HostPromptFieldValue.Items>(fields[0]).Values));
                Assert.Equal(@"LAB\Reader", credential.UserName);
                answerPassword = credential.Password;
                brokerCopy = answerPassword.Copy();
                var count = Assert.IsType<HostPromptFieldValue.Text>(
                    Assert.Single(Assert.IsType<HostPromptFieldValue.Items>(fields[1]).Values));
                Assert.Equal("-17", count.Value);
                return true;
            };
            integer.Text = "-17";
            Click(send);
            Assert.NotNull(answerPassword);
            Assert.Throws<ObjectDisposedException>(() => answerPassword.Length);
            Assert.Equal("synthetic-only".Length, brokerCopy!.Length);
            Assert.Empty(name.Text!);
            Assert.Empty(password.Text!);
        }
        finally
        {
            brokerCopy?.Dispose();
            window.Close();
        }
    }

    private static (Window Window, HostPromptCard Card) OpenCard(params HostPromptFieldKind[] kinds)
    {
        var card = new HostPromptCard();
        var window = new Window { Width = 640, Height = 480, Content = card };
        window.Show();
        card.ShowPrompt(new HostPromptRequest(Guid.NewGuid(), HostPromptKind.Structured, "List input", "", [], null)
        {
            Fields = kinds.Select(kind => new HostPromptField(kind.ToString(), kind.ToString(), "", kind, false, true)
                { IsCollection = true }).ToArray()
        });
        window.UpdateLayout();
        card.FocusInput();
        return (window, card);
    }

    private static T Find<T>(HostPromptCard card, string id) where T : Control =>
        Assert.Single(card.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static bool IsItemInput(TextBox input) =>
        AutomationProperties.GetAutomationId(input)?.StartsWith("HostPromptFieldItemInput", StringComparison.Ordinal) == true;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
    }
}
