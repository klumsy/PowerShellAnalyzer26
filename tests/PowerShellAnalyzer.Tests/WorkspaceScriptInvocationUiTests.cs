using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceScriptInvocationUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletesArgumentShowsSignatureAndJumpsToTheExactScriptWithoutExecutingIt(bool relative)
    {
        using var files = new WorkspaceScriptInvocationTests.Files();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 1050;
        window.Height = 720;
        vm.AutoParse = false;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.Caller, token);
        var caller = vm.SelectedDocument!;
        var invocation = relative ? "& './jobs/Route plan.ps1'" : WorkspaceScriptInvocationTests.Call;
        var session = Assert.IsType<PowerShellSession>(vm.SelectedRunspace!.Session);
        if (relative) await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, files.Root);
        var prefix = invocation + " -Zone 'North";
        const string untouched = " -IncludeMap # keep this note";
        caller.Text = prefix + "Typo'" + untouched;
        caller.CaretOffset = prefix.Length;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view, "Editor");
        Assert.True(view.FocusEditor());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(new[] { "'North Lab'", "'North Ridge'" }, view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, relative ? "relative-script-completion.png" : "companion-script-completion.png", shell.ContentRoot)));

        if (relative)
        {
            var elsewhere = Directory.CreateDirectory(Path.Combine(files.Root, "Elsewhere")).FullName;
            await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, elsewhere);
            Press(Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
            Assert.Equal(prefix + "Typo'" + untouched, caller.Text);
            await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, files.Root);
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        }

        // Mutate the verified disk source while its old row is visible.
        var revised = WorkspaceScriptInvocationTests.Definition.Replace("North Lab", "North Dock", StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.Target, revised, token);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(prefix + "Typo'" + untouched, caller.Text);
        Assert.Equal(new[] { "'North Dock'", "'North Ridge'" }, view.VisibleCompletionItems);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text == invocation + " -Zone 'North Dock'" + untouched);

        editor.CaretOffset = caller.Text.IndexOf("North Dock", StringComparison.Ordinal) + 2;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => FindCard() is { Bounds.Height: > 0 });
        Assert.Equal("Script file | jobs/Route plan.ps1", FindCard()!.FindControl<TextBlock>("SignatureOrigin")!.Text);
        Assert.Equal("-Region", FindCard()!.FindControl<TextBlock>("SignatureActiveParameter")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, relative ? "relative-script-signature.png" : "companion-script-signature.png", shell.ContentRoot)));

        var invocationOffset = invocation.IndexOf("Route plan", StringComparison.Ordinal) + 1;
        editor.CaretOffset = invocationOffset;
        Press(Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == files.Target);
        Assert.Equal(revised, vm.SelectedDocument!.Text);
        Assert.Equal(revised.IndexOf("param(", StringComparison.Ordinal), vm.SelectedDocument.CaretOffset);
        Press(Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(caller, vm.SelectedDocument) && caller.CaretOffset == invocationOffset);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
        Assert.False(File.Exists(files.ExecutionMarker));

        CommandSignatureCard? FindCard() => window.GetVisualDescendants().OfType<CommandSignatureCard>().SingleOrDefault();
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
