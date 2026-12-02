using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceSplatCompletionUiTests
{
    [AvaloniaFact]
    public async Task TabCompletesAQuotedKeyAndValueAndDeclinesAChangedDependency()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 1100;
        window.Height = 760;
        vm.AutoParse = false;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var caller = vm.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var beginning = WorkspaceSplatCompletionTests.ModulePrefix + "\n$route = @{\n    ";
        var ending = "\n}\n" + WorkspaceSplatCompletionTests.Consumer + "\n";

        await OpenAsync("'Re", "Old' = 'East Edge'", ["Region"]);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text == beginning + "'Region' = 'East Edge'" + ending);
        Assert.Equal(beginning.Length + "'Region".Length, editor.CaretOffset);

        await OpenAsync("Region = 'Ea", "Old'", ["'East Edge'", "'East Lab'"]);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Route.psm1", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-splat-parameter-choices.png", shell.ContentRoot)));
        Press(Key.Down, PhysicalKey.ArrowDown);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text == beginning + "Region = 'East Lab'" + ending);

        await OpenAsync("Region = 'Ea", "Old'", ["'East Edge'", "'East Lab'"]);
        var old = caller.Text;
        await File.AppendAllTextAsync(files.ManifestPath, "\n# changed while the popup was open", token);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(old, caller.Text);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        async Task OpenAsync(string left, string right, string[] expected)
        {
            caller.Text = beginning + left + right + ending;
            caller.CaretOffset = beginning.Length + left.Length;
            Assert.True(view.FocusEditor());
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen &&
                window.GetVisualDescendants().OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
            Assert.Equal(expected, view.VisibleCompletionItems);
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
