using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class LiteralJsonCompletionUiTests
{
    [AvaloniaFact]
    public async Task EditorPreviewsAndInsertsANestedJsonFieldWithoutRunningTheRegion()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, model) = (shell.Window, shell.ViewModel);
        window.Width = 1200;
        window.Height = 820;
        model.AutoParse = false;
        var path = Path.Combine(shell.ContentRoot, "scripts", "66v-Literal-Json-IntelliSense-Demo.ps1");
        await model.OpenDocumentFromPathAsync(path, TestContext.Current.CancellationToken);
        var doc = model.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string field = "'Firmware Version'";
        var original = doc.Text;
        var fieldIndex = original.LastIndexOf(field, StringComparison.Ordinal);
        Assert.True(fieldIndex >= 0);
        doc.Text = original.Remove(fieldIndex, field.Length).Insert(fieldIndex, "FirmTypo");
        doc.CaretOffset = fieldIndex + 4;
        Assert.True(editor.FocusEditor());

        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen && editor.VisibleCompletionItems.Contains(field));
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("literal ConvertFrom-Json", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "literal-json-member-intellisense.png", shell.ContentRoot)));

        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !editor.IsCompletionWindowOpen && doc.Text == original);
        Assert.Equal(fieldIndex + field.Length, doc.CaretOffset);
        Assert.DoesNotContain(model.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task CommandBarCompletesTheCommonFieldOfAnUnexecutedJsonArray()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = """'[{"Relay":"Alder","SignalDb":42},{"Relay":"Harbor","NoiseDb":12}]' | ConvertFrom-Json | Select-Object -Property """;
        const string suffix = " # keep";
        command.Text = prefix + "RelTypo" + suffix;
        command.CaretIndex = prefix.Length + 3;
        Assert.True(command.Focus());
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        var row = Assert.Single(runspace.CommandSuggestions);
        Assert.True(LiteralJsonCompletionTests.IsJson(row.Item));
        Assert.Equal("Relay", row.CompletionText);
        Press(window, Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + "Relay" + suffix);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
