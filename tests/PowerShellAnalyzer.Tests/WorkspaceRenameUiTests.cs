using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceRenameUiTests
{
    private const string Old = "Get-PsaRelayStatus";
    private const string New = "Read-PsaRelayStatus";
    private const string Helper = "function Get-PsaRelayStatus { 'ready' }";
    private const string Caller = ". \"$PSScriptRoot/Relay.ps1\"\r\nGet-PsaRelayStatus # Get-PsaRelayStatus\r\n";

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParameterRenameReviewsAndAppliesTheExactDraftBatchOrRejectsAnExternalEdit(bool changeOnDisk)
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        var token = TestContext.Current.CancellationToken;
        var module = await files.WriteAsync("Relay.psm1", WorkspaceParameterRenameTests.Function +
            "\nExport-ModuleMember -Function Get-RelayStatus\n");
        const string import = "Import-Module \"$PSScriptRoot/Relay.psm1\"\n";
        var report = await files.WriteAsync("Report.ps1", import + WorkspaceParameterRenameTests.Direct);
        var splat = await files.WriteAsync("Night.ps1", import + WorkspaceParameterRenameTests.Splat);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(report.Path!, token);
        var draft = vm.SelectedDocument!;
        draft.Text += "# Unrelated unsaved note\n";
        var original = draft.Text;
        var renamed = WorkspaceParameterRenameTests.New;
        var dialog = await ReviewAsync(shell.Window, renamed, original.IndexOf("-TIMEOUT", StringComparison.Ordinal) + 2,
            parameterContextMenu: !changeOnDisk);
        var model = Assert.IsType<WorkspaceReplaceViewModel>(dialog.DataContext);
        await UiTestHost.WaitForAsync(() => model.CanApply || model.Status.Contains("could not", StringComparison.OrdinalIgnoreCase));
        Assert.True(model.CanApply, model.Status);
        Assert.Equal(3, model.Files.Count);
        Assert.All(model.Files, file => Assert.False(file.CanExclude));
        Assert.Contains(model.Files, file => file.RelativePath == "Report.ps1" &&
            file.Lines.Any(line => line.After.Contains("-WindowSeconds:12 -Station Pier", StringComparison.Ordinal)));
        Assert.Contains(model.Files, file => file.RelativePath == "Night.ps1" &&
            file.Lines.Any(line => line.After.Contains("'WindowSeconds' = 25", StringComparison.Ordinal)));
        Assert.Contains("-Timeout to -WindowSeconds", model.Status, StringComparison.Ordinal);
        if (changeOnDisk)
            await File.AppendAllTextAsync(module.Path!, "# Changed externally\n", token);
        else
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "workspace-rename-parameter-preview.png", shell.ContentRoot)));
        Click(dialog, "ApplyWorkspaceReplaceButton");
        if (changeOnDisk)
        {
            await UiTestHost.WaitForAsync(() => model.Status.Contains("sources changed", StringComparison.Ordinal));
            Assert.Equal(original, draft.Text);
            Assert.False(vm.HasWorkspaceReplacementUndo);
            Assert.DoesNotContain(vm.Documents, tab => tab.SourcePath == module.Path);
            dialog.Close();
            return;
        }
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.HasWorkspaceReplacementUndo);
        var moduleTab = Assert.Single(vm.Documents, tab => tab.SourcePath == module.Path);
        Assert.Equal(module.Text.Replace("Timeout", renamed, StringComparison.Ordinal), moduleTab.Text);
        Assert.Contains("-Delay 17", draft.Text, StringComparison.Ordinal);
        Assert.EndsWith("# Unrelated unsaved note\n", draft.Text, StringComparison.Ordinal);
        Assert.True(moduleTab.IsDirty && draft.IsDirty);
        Assert.Equal(report.Text, await File.ReadAllTextAsync(report.Path!, token));
        Assert.Equal(module.Text, await File.ReadAllTextAsync(module.Path!, token));
        Assert.Equal(splat.Text, await File.ReadAllTextAsync(splat.Path!, token));
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        shell.Window.FindControl<MenuItem>("UndoWorkspaceReplaceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(original, draft.Text);
        Assert.Equal(module.Text, moduleTab.Text);
        Assert.True(draft.IsDirty);
        Assert.False(moduleTab.IsDirty);
    }

    [AvaloniaFact]
    public async Task PreviewsAndUndoesARequiredCrossFileBatchWithoutSavingOrExecuting()
    {
        var root = WorkspaceReferenceTests.CreateWorkspace();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var helper = Path.Combine(root.FullName, "Relay.ps1");
            var caller = Path.Combine(root.FullName, "Report.ps1");
            await File.WriteAllTextAsync(helper, Helper, token);
            await File.WriteAllTextAsync(caller, Caller, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var owner = shell.Window;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(helper, token);
            var original = vm.SelectedDocument!;
            var draft = Helper + "\n# keep this local edit";
            original.Text = draft;
            var dialog = await ReviewAsync(owner);
            var model = Assert.IsType<WorkspaceReplaceViewModel>(dialog.DataContext);
            await UiTestHost.WaitForAsync(() => model.CanApply);
            Assert.Equal("Rename Symbol", dialog.Title);
            Assert.All(model.Files, file => Assert.False(file.CanExclude));
            Assert.Equal(2, model.Files.Count);
            Assert.Contains(model.Files, file => file.RelativePath == "Report.ps1" &&
                file.Lines.Any(line => line.After == New + " # " + Old));
            Assert.DoesNotContain(vm.Documents, doc => doc.SourcePath == caller);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "workspace-rename-symbol.png", shell.ContentRoot)));
            Click(dialog, "ApplyWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.HasWorkspaceReplacementUndo);
            Assert.Equal(draft.Replace(Old, New, StringComparison.Ordinal), original.Text);
            var report = Assert.Single(vm.Documents, doc => doc.SourcePath == caller);
            Assert.Equal(Caller.Replace("\r\n" + Old, "\r\n" + New, StringComparison.Ordinal), report.Text);
            Assert.True(report.IsDirty && original.IsDirty);
            Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
            Assert.Equal(Caller, await File.ReadAllTextAsync(caller, token));
            Assert.Equal(Helper, await File.ReadAllTextAsync(helper, token));

            var undo = owner.FindControl<MenuItem>("UndoWorkspaceReplaceMenuItem")!;
            Assert.Equal("Undo Rename Symbol", undo.Header);
            undo.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(draft, original.Text);
            Assert.True(original.IsDirty);
            Assert.Equal(Caller, report.Text);
            Assert.False(report.IsDirty);
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ANewWorkspaceFileAfterReviewVetoesTheEntireRename()
    {
        var root = WorkspaceReferenceTests.CreateWorkspace();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var helper = Path.Combine(root.FullName, "Relay.ps1");
            var caller = Path.Combine(root.FullName, "Report.ps1");
            await File.WriteAllTextAsync(helper, Helper, token);
            await File.WriteAllTextAsync(caller, Caller, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            await vm.OpenDocumentFromPathAsync(helper, token);
            var dialog = await ReviewAsync(shell.Window);
            var model = Assert.IsType<WorkspaceReplaceViewModel>(dialog.DataContext);
            await UiTestHost.WaitForAsync(() => model.CanApply);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "Added.ps1"), $"function {New} {{}}", token);
            Click(dialog, "ApplyWorkspaceReplaceButton");
            await UiTestHost.WaitForAsync(() => model.Status.Contains("sources changed", StringComparison.Ordinal));
            Assert.True(dialog.IsVisible);
            Assert.Equal(Helper, vm.SelectedDocument?.Text);
            Assert.DoesNotContain(vm.Documents, doc => doc.SourcePath == caller);
            Assert.False(vm.HasWorkspaceReplacementUndo);
            dialog.Close();
        }
        finally { root.Delete(recursive: true); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ModuleRenameReviewsManifestAndDraftsAndRejectsAnExternallyChangedManifest(bool changeOnDisk, bool splitSource)
    {
        var token = TestContext.Current.CancellationToken;
        using var files = WorkspaceModuleRenameTests.Files.Create();
        const string loader = ". \"$PSScriptRoot/Public/Signal.ps1\"\n";
        var body = WorkspaceModuleRenameTests.Module;
        var exportOffset = body.IndexOf("Export-ModuleMember", StringComparison.Ordinal);
        var module = await files.WriteAsync("Relay.psm1", splitSource ? loader + body[exportOffset..] : body);
        var declaration = module;
        if (splitSource)
        {
            Directory.CreateDirectory(Path.Combine(files.Root, "Public"));
            declaration = await files.WriteAsync("Public/Signal.ps1", body[..exportOffset]);
        }
        var manifest = await files.WriteAsync("Relay.psd1", WorkspaceModuleRenameTests.Manifest);
        var report = await files.WriteAsync("Report.ps1", WorkspaceModuleRenameTests.Caller);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(declaration.Path!, token);
        var dialog = await ReviewAsync(shell.Window, WorkspaceModuleRenameTests.New);
        var model = Assert.IsType<WorkspaceReplaceViewModel>(dialog.DataContext);
        await UiTestHost.WaitForAsync(() => model.CanApply);
        Assert.Equal(splitSource ? 4 : 3, model.Files.Count);
        Assert.All(model.Files, file => Assert.False(file.CanExclude));
        Assert.Contains(model.Files, file => file.RelativePath == manifest.DisplayPath &&
            file.Lines.Any(line => line.After.Contains("FunctionsToExport = @('Read-PsaSignal')", StringComparison.Ordinal)));

        if (changeOnDisk) await File.AppendAllTextAsync(manifest.Path!, "# changed after review\n", token);
        else Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog,
            splitSource ? "workspace-helper-module-rename.png" : "workspace-module-rename.png", shell.ContentRoot)));
        Click(dialog, "ApplyWorkspaceReplaceButton");
        if (changeOnDisk)
        {
            await UiTestHost.WaitForAsync(() => model.Status.Contains("sources changed", StringComparison.Ordinal));
            Assert.False(vm.HasWorkspaceReplacementUndo);
            Assert.DoesNotContain(vm.Documents, tab => tab.SourcePath == report.Path || tab.SourcePath == manifest.Path);
            Assert.Equal(declaration.Text, vm.SelectedDocument!.Text);
            dialog.Close();
            return;
        }

        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.HasWorkspaceReplacementUndo);
        var manifestTab = Assert.Single(vm.Documents, tab => tab.SourcePath == manifest.Path);
        Assert.True(manifestTab.IsDirty);
        Assert.Contains("FunctionsToExport = @('Read-PsaSignal')", manifestTab.Text, StringComparison.Ordinal);
        Assert.Contains("Relay\\Read-PsaSignal\nSignal", Assert.Single(vm.Documents, tab => tab.SourcePath == report.Path).Text, StringComparison.Ordinal);
        foreach (var source in new[] { module, manifest, report, declaration }.Distinct())
            Assert.Equal(source.Text, await File.ReadAllTextAsync(source.Path!, token));
        Assert.Contains(vm.Documents, tab => tab.SourcePath == declaration.Path && tab.IsDirty &&
            tab.Text.Contains("function Read-PsaSignal", StringComparison.Ordinal));
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
        shell.Window.FindControl<MenuItem>("UndoWorkspaceReplaceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(manifest.Text, manifestTab.Text);
        Assert.False(manifestTab.IsDirty);
        Assert.Single(vm.Documents, tab => tab.SourcePath == declaration.Path && !tab.IsDirty && tab.Text == declaration.Text);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShippedModuleDemoReviewsAndUndoesTheExportListOrRejectsAStaleHelper(bool changedOnDisk)
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        var token = TestContext.Current.CancellationToken;
        var demo = Path.Combine(TestPaths.FindRepoRoot(), "scripts", "ModuleRenameDemo");
        Directory.CreateDirectory(Path.Combine(files.Root, "Public"));
        foreach (var name in new[] { "RelayHealth.psm1", "RelayHealth.psd1", "Public/RelayHealth.ps1" })
            await CopyAsync(name);
        var exports = await CopyAsync("PublicExports.ps1");
        var report = await CopyAsync("Report.ps1");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(report.Path!, token);
        var reportTab = vm.SelectedDocument!;
        const string qualifier = "RelayHealth\\";
        var dialog = await ReviewAsync(shell.Window, "Read-PSARelayHealth",
            report.Text.IndexOf(qualifier + "Get-FieldPSARelayHealth", StringComparison.Ordinal) + qualifier.Length + 4);
        var model = Assert.IsType<WorkspaceReplaceViewModel>(dialog.DataContext);
        await UiTestHost.WaitForAsync(() => !model.IsBusy);
        Assert.True(model.CanApply, model.Status);
        Assert.Equal(5, model.Files.Count);
        Assert.All(model.Files, file => Assert.False(file.CanExclude));
        var list = Assert.Single(model.Files, file => file.RelativePath == "PublicExports.ps1");
        Assert.Contains(list.Lines, line => line.After == "$script:PublicFunctions = @('Read-PSARelayHealth')");
        Assert.DoesNotContain(vm.Documents, tab => tab.SourcePath == exports.Path);

        if (changedOnDisk) await File.AppendAllTextAsync(exports.Path!, "# Changed after preview\n", token);
        else
        {
            dialog.FindControl<ListBox>("WorkspaceReplaceFiles")!.SelectedItem = list;
            var preview = dialog.FindControl<ListBox>("WorkspaceReplacePreview")!;
            await UiTestHost.WaitForAsync(() => preview.GetVisualDescendants().OfType<ListBoxItem>().Any(item =>
                item.IsEffectivelyVisible && item.Bounds.Height > 0 && Equals(item.DataContext, list.Lines[0])));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "workspace-literal-export-rename.png", shell.ContentRoot)));
        }
        Click(dialog, "ApplyWorkspaceReplaceButton");
        if (changedOnDisk)
        {
            await UiTestHost.WaitForAsync(() => model.Status.Contains("sources changed", StringComparison.Ordinal));
            Assert.False(vm.HasWorkspaceReplacementUndo);
            Assert.Equal(report.Text, reportTab.Text);
            Assert.DoesNotContain(vm.Documents, tab => tab.SourcePath == exports.Path);
            dialog.Close();
            return;
        }

        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.HasWorkspaceReplacementUndo);
        var exportsTab = Assert.Single(vm.Documents, tab => tab.SourcePath == exports.Path);
        Assert.True(exportsTab.IsDirty);
        Assert.Equal(exports.Text.Replace("Get-PSARelayHealth", "Read-PSARelayHealth", StringComparison.Ordinal), exportsTab.Text);
        Assert.Contains("RelayHealth\\Read-FieldPSARelayHealth", reportTab.Text, StringComparison.Ordinal);
        Assert.Contains("FieldRelayHealth -Station", reportTab.Text, StringComparison.Ordinal);
        Assert.Equal(exports.Text, await File.ReadAllTextAsync(exports.Path!, token));
        Assert.Equal(report.Text, await File.ReadAllTextAsync(report.Path!, token));
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        shell.Window.FindControl<MenuItem>("UndoWorkspaceReplaceMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(exports.Text, exportsTab.Text);
        Assert.Equal(report.Text, reportTab.Text);
        Assert.False(exportsTab.IsDirty);

        async Task<WorkspaceSource> CopyAsync(string name) =>
            await files.WriteAsync(name, await File.ReadAllTextAsync(Path.Combine(demo, name), token));
    }

    private static async Task<WorkspaceReplaceWindow> ReviewAsync(Window owner, string replacement = New, int? caret = null,
        bool parameterContextMenu = false)
    {
        Assert.True(owner.FindControl<DocumentAreaView>("DocumentArea")!.FocusActiveEditor());
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(owner, "Editor");
        editor.CaretOffset = caret ?? "function ".Length;
        if (parameterContextMenu)
        {
            owner.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            owner.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
            var view = editor.TextArea.TextView;
            await UiTestHost.WaitForAsync(() => view.ContextMenu is { IsOpen: true } menu &&
                menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Rename Parameter...")));
            var context = view.ContextMenu!;
            Assert.Single(context.Items.OfType<MenuItem>(), item => Equals(item.Header, "Rename Parameter..."))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            context.Close();
        }
        else
            owner.FindControl<MenuItem>("RenameWorkspaceSymbolMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => owner.OwnedWindows.OfType<WorkspaceReplaceWindow>().Any());
        var dialog = Assert.Single(owner.OwnedWindows.OfType<WorkspaceReplaceWindow>());
        dialog.FindControl<TextBox>("RenameSymbolInput")!.Text = replacement;
        Click(dialog, "ReviewWorkspaceRenameButton");
        return dialog;
    }

    private static void Click(Window window, string name) =>
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
