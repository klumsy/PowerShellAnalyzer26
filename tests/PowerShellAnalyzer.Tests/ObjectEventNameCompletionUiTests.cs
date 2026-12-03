using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ObjectEventNameCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompletingAnEventChangesOnlyTheArgumentWithoutRunningTheCommand(bool useEditor)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        window.Width = 1240;
        window.Height = 810;
        owner.AutoParse = false;
        const string commandPrefix = "Register-ObjectEvent -InputObject $source -EventName ";
        const string original = "'CollectionTypo'";
        const string accepted = "'CollectionChanged'";
        const string suffix = " -SourceIdentifier RelayRoster";

        if (useEditor)
        {
            var prefix = "#region @1 Observe changes to the relay roster\n" + ObjectEventNameCompletionTests.Setup + "\n" + commandPrefix;
            var document = owner.SelectedDocument!;
            var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
            document.Text = prefix + original + suffix + "\n#endregion";
            document.CaretOffset = prefix.Length + 4;
            Assert.True(editor.FocusEditor());
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(accepted));
            var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
            Assert.Contains(".NET event on ObservableCollection[string]", details.FindControl<TextBlock>("CandidateDetails")!.Text);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "object-event-name-intellisense.png", shell.ContentRoot)));
            Press(window, Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => document.Text == prefix + accepted + suffix + "\n#endregion");
        }
        else
        {
            var prefix = ObjectEventNameCompletionTests.Setup + "; " + commandPrefix;
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var command = workspace.FindControl<TextBox>("CommandBox")!;
            var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
            command.Text = prefix + original + suffix;
            command.CaretIndex = prefix.Length + 4;
            Assert.True(command.Focus());
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => popup.IsOpen);
            Assert.Equal(accepted, Assert.Single(owner.SelectedRunspace!.CommandSuggestions).Item.CompletionText);
            Press(window, Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + accepted + suffix);
        }

        Assert.DoesNotContain(owner.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
