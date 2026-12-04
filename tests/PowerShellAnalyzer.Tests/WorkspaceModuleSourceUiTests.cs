using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleSourceUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignatureFollowsTheArgumentThenDefinitionJumpsAndBackReturnsToTheCall(bool pipeline)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 1050;
        window.Height = 720;
        vm.AutoParse = false;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var caller = vm.SelectedDocument!;
        const string call = "Network\\Get-PsaRouteStatus -Region 'East Lab' -RouteId 'relay-17'";
        var text = pipeline
            ? "begin {\n    Import-Module \"$PSScriptRoot/Network.psd1\"\n}\nprocess {\n    " + call + "\n}"
            : WorkspaceModuleSourceTests.ManifestImport + "\n" + call;
        caller.Text = text;
        caller.CaretOffset = text.IndexOf("East Lab", StringComparison.Ordinal) + 2;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        Assert.True(view.FocusEditor());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => FindCard() is { Bounds.Height: > 0 });
        Assert.Equal("Module file | Network | Route.psm1", FindCard()!.FindControl<TextBlock>("SignatureOrigin")!.Text);
        Assert.Equal("-Region", FindCard()!.FindControl<TextBlock>("SignatureActiveParameter")!.Text);
        Assert.DoesNotContain(vm.Documents, doc => doc.SourcePath == files.ModulePath || doc.SourcePath == files.ManifestPath);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        editor.CaretOffset = text.IndexOf("relay-17", StringComparison.Ordinal) + 2;
        await UiTestHost.WaitForAsync(() => FindCard()?.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-RouteId");
        var screenshotName = pipeline ? "workspace-module-pipeline" : "workspace-module";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, screenshotName + "-signature-1050.png", shell.ContentRoot)));

        var callOffset = text.IndexOf("Get-PsaRouteStatus", StringComparison.Ordinal) + 3;
        editor.CaretOffset = callOffset;
        Press(Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        var source = await File.ReadAllTextAsync(files.ModulePath, token);
        var offset = source.IndexOf("Get-PsaRouteStatus", StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == files.ModulePath &&
            UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor").CaretOffset == offset);
        Assert.False(vm.SelectedDocument!.IsDirty);
        Assert.Contains("Module definition (Network)", vm.StatusText);
        Assert.Null(FindCard());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, screenshotName + "-definition-1050.png", shell.ContentRoot)));

        Press(Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(caller, vm.SelectedDocument) &&
            UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor").CaretOffset == callOffset);
        Assert.Equal(text, caller.Text);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);

        CommandSignatureCard? FindCard() => window.GetVisualDescendants().OfType<CommandSignatureCard>().SingleOrDefault();
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaTheory]
    [InlineData("nested")]
    [InlineData("nested-manifest")]
    [InlineData("split")]
    [InlineData("folder")]
    [InlineData("recursive-folder")]
    [InlineData("file-lists")]
    [InlineData("joined-paths")]
    [InlineData("required-module")]
    public async Task MultiFileModuleCompletesValuesShowsSignatureAndOpensTheExactChildSource(string layout)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var requiredModule = layout == "required-module";
        var nestedManifest = layout == "nested-manifest";
        var splitSource = layout != "nested" && !nestedManifest;
        var child = layout switch
        {
            "folder" => await WorkspaceModuleFolderLoadTests.WriteFixtureAsync(files, WorkspaceModuleFolderLoadTests.Loop, token),
            "joined-paths" => await WorkspaceModuleFolderLoadTests.WriteJoinedFixtureAsync(files, token),
            "recursive-folder" => await WorkspaceModuleFolderLoadTests.WriteRecursiveFixtureAsync(files, WorkspaceModuleFolderLoadTests.RecursiveLoop, token),
            "file-lists" => await WorkspaceModuleFileListTests.WriteFixtureAsync(files, token),
            "required-module" => await WorkspaceModuleRequirementsTests.WriteFixtureAsync(files, token),
            "nested-manifest" => await WorkspaceModuleNestedTests.WriteManifestFixtureAsync(files,
                "@{ ModuleName = './Parts/Ridge.psd1'; RequiredVersion = '2.1' }"),
            "split" => await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, token),
            _ => await WorkspaceModuleNestedTests.WriteFixtureAsync(files, "default", token)
        };
        var module = requiredModule ? WorkspaceModuleRequirementsTests.Module : "Network";
        var command = requiredModule ? WorkspaceModuleRequirementsTests.Command :
            splitSource ? WorkspaceModuleHelpersTests.Command : WorkspaceModuleNestedTests.NestedFunction;
        var relative = requiredModule ? WorkspaceModuleRequirementsTests.SourcePath :
            splitSource ? WorkspaceModuleHelpersTests.RelativeLeaf : WorkspaceModuleNestedTests.NestedFile;
        var source = await File.ReadAllTextAsync(child, token);
        var screenshotName = requiredModule ? "workspace-required-module" : $"workspace-{layout}-module";
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 1120;
        window.Height = 720;
        vm.AutoParse = false;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var caller = vm.SelectedDocument!;
        var import = nestedManifest ? "Import-Module -Name \"$PSScriptRoot/Network.psd1\"\n" : WorkspaceModuleNestedTests.ManifestImport;
        var prefix = import + $"\n{module}\\{command} -Station No";
        const string comment = " # keep this note";
        caller.Text = prefix + "Typo" + comment;
        caller.CaretOffset = prefix.Length;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var added = layout == "recursive-folder"
            ? Path.Combine(Directory.CreateDirectory(Path.Combine(files.Root, "Public", "Empty")).FullName, "Duplicate.ps1") : null;
        Assert.True(view.FocusEditor());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["'North Lab'"], view.VisibleCompletionItems);
        if (added is not null)
        {
            // Keep the original source files unchanged; adding a conflicting child must retire the popup row.
            await File.WriteAllTextAsync(added, $"function {command} {{ }}", token);
            Press(Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
            Assert.Equal(prefix + "Typo" + comment, caller.Text);
            File.Delete(added);
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            Assert.Equal(["'North Lab'"], view.VisibleCompletionItems);
        }
        if (requiredModule || nestedManifest)
        {
            var manifest = requiredModule ? Path.Combine(files.Root, WorkspaceModuleRequirementsTests.ManifestPath) : Path.ChangeExtension(child, ".psd1");
            var original = await File.ReadAllTextAsync(manifest, token);
            await File.WriteAllTextAsync(manifest, requiredModule ? original.Replace("1.2.0", "1.2.1", StringComparison.Ordinal) :
                original.Replace("'2.1'", "'2.2'", StringComparison.Ordinal), token);
            Press(Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => !view.IsCompletionWindowOpen);
            Assert.Equal(prefix + "Typo" + comment, caller.Text);
            await File.WriteAllTextAsync(manifest, original, token);
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            Assert.Equal(["'North Lab'"], view.VisibleCompletionItems);
        }
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text == prefix[..^2] + "'North Lab'" + comment);

        editor.CaretOffset = caller.Text.IndexOf("North Lab", StringComparison.Ordinal) + 2;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text == $"Module file | {module} | {relative}" &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        Assert.DoesNotContain(vm.Documents, doc => doc.SourcePath == child || doc.SourcePath == files.ManifestPath);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, screenshotName + "-signature.png", shell.ContentRoot)));

        editor.CaretOffset = caller.Text.IndexOf(command, StringComparison.Ordinal) + 3;
        Press(Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        var offset = source.IndexOf(command, StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == child &&
            UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor").CaretOffset == offset);
        Assert.False(vm.SelectedDocument!.IsDirty);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, screenshotName + "-definition.png", shell.ContentRoot)));

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaTheory]
    [InlineData("66b-Nested-Module-IntelliSense-Demo.ps1", "intellisense-joined-module-demo.png", false)]
    [InlineData("67b-Assigned-Module-IntelliSense-Demo.ps1", "intellisense-assigned-module-call.png", true)]
    public async Task ShippedSignalSurveyDemoCompletesJoinedPublicFilesAndNavigatesWithoutImport(
        string demo, string screenshot, bool assigned)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var token = TestContext.Current.CancellationToken;
        var scripts = Path.Combine(shell.ContentRoot, "scripts");
        await vm.OpenFolderAsync(scripts, token);
        await vm.OpenDocumentFromPathAsync(Path.Combine(scripts, demo), token);
        var caller = vm.SelectedDocument!;
        var before = caller.Text;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        Assert.True(view.FocusEditor());
        editor.CaretOffset = caller.Text.IndexOf("'North Lab'", StringComparison.Ordinal) + "'North".Length;

        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["'North Lab'", "'North Ridge'"], view.VisibleCompletionItems);
        Press(Key.Down, PhysicalKey.ArrowDown);
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text.Contains("-Station 'North Ridge' -Batch 8", StringComparison.Ordinal));
        Assert.Equal(before.Replace("'North Lab'", "'North Ridge'", StringComparison.Ordinal), caller.Text);

        editor.CaretOffset = caller.Text.IndexOf("'North Ridge'", StringComparison.Ordinal) + 3;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text is { } origin &&
            origin.StartsWith("Module file | SignalSurvey | ", StringComparison.Ordinal) &&
            origin.EndsWith("/Get-PSASignalReading.ps1", StringComparison.Ordinal) &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, screenshot, shell.ContentRoot)));

        editor.CaretOffset = caller.Text.IndexOf("Get-PSASignalReading -Station", StringComparison.Ordinal) + 4;
        Press(Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        var leaf = Path.Combine(scripts, "SignalSurvey", "Modules", "Public", "Readings", "Get-PSASignalReading.ps1");
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == leaf);
        Assert.False(vm.SelectedDocument!.IsDirty);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);
        if (assigned)
        {
            Press(Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedDocument, caller) &&
                editor.CaretOffset == caller.Text.IndexOf("Get-PSASignalReading -Station", StringComparison.Ordinal) + 4);
            Assert.Contains("$readings = @(SignalSurvey\\Get-PSASignalReading -Station 'North Ridge' -Batch 8)", caller.Text);
            Assert.True(caller.IsDirty);
            Assert.Equal(before, await File.ReadAllTextAsync(caller.SourcePath!, token));
        }

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            shell.Window.KeyPress(key, modifiers, physical, null);
            shell.Window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task LiteralExportListAliasCompletesAndNavigatesFromAnUnsavedAssignment()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var token = TestContext.Current.CancellationToken;
        var scripts = Path.Combine(shell.ContentRoot, "scripts");
        var path = Path.Combine(scripts, "67c-Literal-Export-List-IntelliSense-Demo.ps1");
        var target = Path.Combine(scripts, "RelayExportLists", "Readings.ps1");
        await vm.OpenFolderAsync(scripts, token);
        await vm.OpenDocumentFromPathAsync(path, token);
        var caller = vm.SelectedDocument!;
        var initial = caller.Text;
        const string alias = "Get-PSARelaySample";
        const string function = "Get-PSARelayMeasurement";
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        Assert.True(view.FocusEditor());
        editor.CaretOffset = initial.IndexOf("'North Lab'", StringComparison.Ordinal) + "'North".Length;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["'North Lab'", "'North Ridge'"], view.VisibleCompletionItems);
        Press(Key.Down, PhysicalKey.ArrowDown);
        Press(Key.Tab, PhysicalKey.Tab);
        var edited = initial.Replace("'North Lab'", "'North Ridge'", StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => caller.Text == edited);
        editor.CaretOffset = edited.IndexOf("'North Ridge'", StringComparison.Ordinal) + 4;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text == "Module file | RelayExportLists | RelayExportLists/Readings.ps1" &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "intellisense-literal-export-list.png", shell.ContentRoot)));

        var call = caller.Text.IndexOf(alias, StringComparison.Ordinal) + 4;
        editor.CaretOffset = call;
        Press(Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        var source = await File.ReadAllTextAsync(target, token);
        var declaration = source.IndexOf("function " + function, StringComparison.Ordinal) + "function ".Length;
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == target &&
            UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor").CaretOffset == declaration);
        Press(Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedDocument, caller) &&
            UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor").CaretOffset == call);
        Assert.True(caller.IsDirty);
        Assert.Equal(initial, await File.ReadAllTextAsync(path, token));
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaTheory]
    [InlineData("66d-Required-Module-IntelliSense-Demo.ps1", "intellisense-join-caller-import.png")]
    [InlineData("66zv-Assigned-Module-Path-IntelliSense-Demo.ps1", "intellisense-assigned-module-path.png")]
    public async Task ShippedRouteSurveyCompletesThroughAJoinedImportAndOpensItsDependency(string demo, string screenshot)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var token = TestContext.Current.CancellationToken;
        var scripts = Path.Combine(shell.ContentRoot, "scripts");
        await vm.OpenFolderAsync(scripts, token);
        await vm.OpenDocumentFromPathAsync(Path.Combine(scripts, demo), token);
        var caller = vm.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        Assert.True(view.FocusEditor());
        caller.Text = caller.Text.Replace("'North Pier'", "'Nope'", StringComparison.Ordinal);
        editor.CaretOffset = caller.Text.IndexOf("'Nope'", StringComparison.Ordinal) + "'No".Length;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("'North Pier'"));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => caller.Text.Contains("-Station 'North Pier'", StringComparison.Ordinal));

        editor.CaretOffset = caller.Text.IndexOf("'North Pier'", StringComparison.Ordinal) + 4;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text == "Module file | RouteSurveyCore | RouteSurvey/Core/RouteSurveyCore.psm1" &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, screenshot, shell.ContentRoot)));

        editor.CaretOffset = caller.Text.IndexOf("Get-PSASurveyCheckpoint", StringComparison.Ordinal) + 4;
        Press(Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        var file = Path.Combine(scripts, "RouteSurvey", "Core", "RouteSurveyCore.psm1");
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == file);
        Assert.False(vm.SelectedDocument!.IsDirty);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText || block.Entries.Count > 0);

        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }

    [AvaloniaFact]
    public async Task ManifestDraftEditRetiresTheCardAndJumpUsesTheExactOpenModuleDraft()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        vm.AutoParse = false;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.ModulePath, token);
        var module = vm.SelectedDocument!;
        var savedModule = module.Text;
        module.Text = "# Unsaved module definition\n\n" + module.Text;
        await vm.OpenDocumentFromPathAsync(files.ManifestPath, token);
        var manifest = vm.SelectedDocument!;
        var originalManifest = manifest.Text;
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var caller = vm.SelectedDocument!;
        caller.Text = WorkspaceModuleSourceTests.ManifestImport + "gpRoute -Region 'East Lab'";
        caller.CaretOffset = caller.Text.Length;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        Assert.True(view.FocusEditor());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => FindCard()?.FindControl<TextBlock>("SignatureOrigin")?.Text == "Module draft | Network | Route.psm1");
        manifest.Text = originalManifest.Replace("@('gpRoute')", "@()", StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => FindCard() is null);

        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        editor.CaretOffset = caller.Text.IndexOf("gpRoute", StringComparison.Ordinal) + 2;
        await view.GoToDefinitionAtCaretAsync();
        Assert.Same(caller, vm.SelectedDocument);
        manifest.Text = originalManifest + "\n# Unsaved manifest note";
        await view.GoToDefinitionAtCaretAsync();
        var offset = module.Text.IndexOf("Get-PsaRouteStatus", StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(module, vm.SelectedDocument) &&
            UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor").CaretOffset == offset);
        Assert.True(module.IsDirty);
        Assert.Equal(savedModule, await File.ReadAllTextAsync(files.ModulePath, token));
        Assert.Single(vm.Documents, document => document.SourcePath == files.ModulePath);

        CommandSignatureCard? FindCard() => window.GetVisualDescendants().OfType<CommandSignatureCard>().SingleOrDefault();
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
