using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleCompletionUiTests
{
    [AvaloniaFact]
    public async Task PrefixedAliasAcceptsTheLiteralParameterValueWithoutImporting()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        vm.AutoParse = false;
        var window = shell.Window;
        window.Width = 1140;
        window.Height = 730;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var caller = vm.SelectedDocument!;
        const string prefix = "#region @1 Review a lab route\nImport-Module -Prefix 'Lab' -Name \"$PSScriptRoot/Network.psd1\"\n\nLabgpRoute -Region ";
        const string suffix = " # keep this note\n#endregion";
        caller.Text = prefix + "EaOld" + suffix;
        caller.CaretOffset = prefix.Length + 2;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        Assert.True(editor.FocusEditor());
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        window.KeyRelease(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => editor.VisibleCompletionItems.Contains("'East Lab'"));
        Assert.Equal(["'East Edge'", "'East Lab'"], editor.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "prefixed-module-intellisense.png", shell.ContentRoot)));
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        await UiTestHost.WaitForAsync(() => caller.Text == prefix + "'East Lab'" + suffix);
        Assert.DoesNotContain(vm.Documents, doc => doc.SourcePath == files.ModulePath || doc.SourcePath == files.ManifestPath);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
    }

    [AvaloniaFact]
    public async Task UsingManifestOffersUnopenedModulesAndAcceptsSelectedValueInTheEditor()
    {
        var token = TestContext.Current.CancellationToken;
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        vm.AutoParse = false;
        var window = shell.Window;
        window.Width = 1050;
        window.Height = 700;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var caller = vm.SelectedDocument!;
        const string prefix = "using module './Network.psd1'\n\nNetwork\\Get-PsaRouteStatus -Region Ea";
        const string suffix = " # keep existing script suffix";
        caller.Text = prefix + "Old" + suffix;
        caller.CaretOffset = prefix.Length;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        Assert.True(view.FocusEditor());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen &&
            window.GetVisualDescendants().OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(["'East Edge'", "'East Lab'"], view.VisibleCompletionItems);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        Assert.Contains("Route.psm1", details.FindControl<TextBlock>("CandidateDetails")!.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-module-completion-1050.png", shell.ContentRoot)));
        Press(Key.Down, PhysicalKey.ArrowDown);
        Press(Key.Tab, PhysicalKey.Tab);
        var expected = prefix[..^2] + "'East Lab'";
        Assert.Equal(expected + suffix, caller.Text);
        Assert.Equal(expected.Length, editor.CaretOffset);
        Assert.DoesNotContain(vm.Documents, doc => doc.SourcePath == files.ModulePath || doc.SourcePath == files.ManifestPath);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);

        caller.Text = prefix[..^1] + "Old" + suffix;
        caller.CaretOffset = prefix.Length - 1;
        window.KeyTextInput("a");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["'East Edge'", "'East Lab'"], view.VisibleCompletionItems);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
