using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

[Collection("Named module environment")]
public sealed class WorkspaceNamedModuleUiTests
{
    [AvaloniaFact]
    public async Task VersionPinnedMultilineModuleCompletesThePinnedClassFromTheLiveEditor()
    {
        using var files = new WorkspaceNamedModuleTests.Fixture();
        using var environment = new WorkspaceNamedModuleTests.ModuleEnvironment();
        var token = TestContext.Current.CancellationToken;
        var marker = WorkspaceModuleTypeCompletionTests.WriteTypes(files, "1.0.0", "RegionPinned");
        WorkspaceModuleTypeCompletionTests.WriteTypes(files, WorkspaceNamedModuleTests.Current, "RegionLatest");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        environment.Use(files.ModuleRoot);
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1100;
        window.Height = 745;
        vm.AutoParse = true;
        await vm.OpenFolderAsync(files.Files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.Files.CallerPath, token);
        var document = vm.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string before = "using module @{\r\n    ModuleName = '" + WorkspaceNamedModuleTests.Module + "'\r\n" +
            "    RequiredVersion = '1.0.0'\r\n}\r\nusing namespace System.Text\r\n\r\n#region @1 Relay status\r\n" +
            "$relay = [PsaRelayRecord]::new('North Beacon')\r\n$relay.";
        const string tail = " # selected deployment\r\n#endregion";
        document.Text = before + "RegTypo" + tail;
        editor.CaretOffset = before.Length + 3;
        Assert.True(view.FocusEditor());
        await UiTestHost.WaitForAsync(() => document.ParseSummary.StartsWith("Syntax only", StringComparison.Ordinal));
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        window.KeyRelease(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("RegionPinned"));
        Assert.DoesNotContain("RegionLatest", view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "version-pinned-module-intellisense.png", shell.ContentRoot)));
        files.WriteVersion("3.0.0");
        WorkspaceModuleTypeCompletionTests.WriteTypes(files, "3.0.0", "RegionUnpinned");
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        await UiTestHost.WaitForAsync(() => document.Text == before + "RegionPinned" + tail);
        Assert.Equal(before.Length + "RegionPinned".Length, editor.CaretOffset);
        Assert.False(File.Exists(marker));
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count != 0);
    }

    [AvaloniaFact]
    public async Task TypeMembersAcceptTheBoundVersionAndReplaceOnlyTheActiveToken()
    {
        using var files = new WorkspaceNamedModuleTests.Fixture();
        using var environment = new WorkspaceNamedModuleTests.ModuleEnvironment();
        var token = TestContext.Current.CancellationToken;
        var marker = WorkspaceModuleTypeCompletionTests.WriteTypes(files, WorkspaceNamedModuleTests.Current);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        environment.Use(files.ModuleRoot);
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1160;
        window.Height = 770;
        vm.AutoParse = false;
        await vm.OpenFolderAsync(files.Files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.Files.CallerPath, token);
        var document = vm.SelectedDocument!;
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        const string body = "using module '" + WorkspaceNamedModuleTests.Module + "'\r\n\r\n" +
            "#region @1 Relay status\r\n$relay = [PsaRelayRecord]::new('North Beacon')\r\n$relay.";
        const string suffix = "ionTypo # keep this note\r\n#endregion";
        document.Text = body + "Reg" + suffix;
        document.CaretOffset = body.Length + 3;
        Assert.True(editorView.FocusEditor());

        await ShowCompletionAsync("Region");
        files.WriteVersion("3.0.0");
        WorkspaceModuleTypeCompletionTests.WriteTypes(files, "3.0.0", "RegionLabel");
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !editorView.IsCompletionWindowOpen);
        Assert.Equal(body + "Reg" + suffix, document.Text);

        await ShowCompletionAsync("RegionLabel");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-module-class-member.png", shell.ContentRoot)));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == body + "RegionLabel # keep this note\r\n#endregion");
        Assert.Equal(body.Length + "RegionLabel".Length, editor.CaretOffset);
        Assert.False(File.Exists(marker));
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count != 0);

        async Task ShowCompletionAsync(string member)
        {
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen && editorView.VisibleCompletionItems.Contains(member));
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task RejectsStaleTabThenCompletesAndNavigatesToTheNewVersion()
    {
        using var files = new WorkspaceNamedModuleTests.Fixture();
        using var environment = new WorkspaceNamedModuleTests.ModuleEnvironment();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        environment.Use(files.ModuleRoot);
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1190;
        window.Height = 770;
        vm.AutoParse = false;
        await vm.OpenFolderAsync(files.Files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.Files.CallerPath, token);
        var document = vm.SelectedDocument!;
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        const string preamble = "using module '" + WorkspaceNamedModuleTests.Module + "'\n\n";
        const string call = WorkspaceNamedModuleTests.Module + "\\" + WorkspaceNamedModuleTests.Command;
        const string prefix = preamble + call + " -Station Nor";
        const string suffix = "thTypo # leave this comment";
        document.Text = prefix + suffix;
        document.CaretOffset = prefix.Length;
        Assert.True(editorView.FocusEditor());

        await ShowCompletionAsync();
        files.WriteVersion("3.0.0");
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !editorView.IsCompletionWindowOpen);
        Assert.Equal(prefix + suffix, document.Text);

        await ShowCompletionAsync();
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => document.Text == prefix[..^3] + "'North Lab' # leave this comment");
        editor.CaretOffset = document.Text.IndexOf("North Lab", StringComparison.Ordinal) + 3;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text?.Contains("/3.0.0/", StringComparison.Ordinal) == true &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        var signatureCard = Assert.Single(window.GetVisualDescendants().OfType<CommandSignatureCard>());
        var oldHelp = signatureCard.DataContext;
        editor.Document.Insert(preamble.Length, "# Keep refreshing after this edit\n");
        await UiTestHost.WaitForAsync(() => signatureCard.IsEffectivelyVisible && !ReferenceEquals(oldHelp, signatureCard.DataContext) &&
            signatureCard.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-named-module-signature.png", shell.ContentRoot)));

        editor.CaretOffset = document.Text.IndexOf(WorkspaceNamedModuleTests.Command, StringComparison.Ordinal) + 4;
        Press(Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        var target = files.Source("3.0.0");
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == target);
        Assert.False(vm.SelectedDocument!.IsDirty);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count != 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-named-module-definition.png", shell.ContentRoot)));

        async Task ShowCompletionAsync()
        {
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen && editorView.VisibleCompletionItems.Contains("'North Lab'"));
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
