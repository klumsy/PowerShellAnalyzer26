using System.Management.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceAuthoringWorkflowUiTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AuthorsNavigatesRunsAndSavesASplitModuleProjectFromAnotherWorkingDirectory(bool usingModule)
    {
        using var files = new WorkspaceModuleCompletionTests.Files(" survey's project");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1360;
        window.Height = 850;
        var scripts = Path.Combine(shell.ContentRoot, "scripts");
        var module = Path.Combine(scripts, "SignalSurvey");
        foreach (var path in Directory.EnumerateFiles(module, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(files.Root, Path.GetRelativePath(scripts, path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(path, copy);
        }

        var saved = await File.ReadAllTextAsync(Path.Combine(scripts, "66b-Nested-Module-IntelliSense-Demo.ps1"), token);
        if (!usingModule)
            saved = saved.Replace("using module './SignalSurvey/SignalSurvey.psd1'",
                "Import-Module -Name (Join-Path $PSScriptRoot 'SignalSurvey/SignalSurvey.psd1')", StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.CallerPath, saved, token);

        var runspace = vm.SelectedRunspace!;
        var location = Directory.CreateDirectory(Path.Combine(files.Root, "Working")).FullName;
        vm.AutoParse = false;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsStartingProfile && runspace.ProviderItems.Count > 0);
        Assert.Null((await runspace.Session.TrySetProviderLocationAsync(LocationContext(), "FileSystem::" + location, token)).Error);
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(files.CallerPath, token);
        var caller = vm.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        Assert.True(view.FocusEditor());
        editor.CaretOffset = caller.Text.IndexOf("'North Lab'", StringComparison.Ordinal) + "'North".Length;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("'North Ridge'"));
        Press(Key.Down, PhysicalKey.ArrowDown);
        Press(Key.Tab, PhysicalKey.Tab);
        var draft = saved.Replace("'North Lab'", "'North Ridge'", StringComparison.Ordinal);
        await UiTestHost.WaitForAsync(() => caller.Text == draft);

        editor.CaretOffset = draft.IndexOf("'North Ridge'", StringComparison.Ordinal) + 4;
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card =>
            card.FindControl<TextBlock>("SignatureOrigin")?.Text ==
                "Module file | SignalSurvey | SignalSurvey/Modules/Public/Readings/Get-PSASignalReading.ps1" &&
            card.FindControl<TextBlock>("SignatureActiveParameter")?.Text == "-Station"));
        if (usingModule)
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-authoring-signature.png", shell.ContentRoot)));

        var callOffset = draft.IndexOf("Get-PSASignalReading", StringComparison.Ordinal) + 4;
        editor.CaretOffset = callOffset;
        Press(Key.F12, PhysicalKey.F12, RawInputModifiers.Alt);
        var leaf = Path.Combine(files.Root, "SignalSurvey", "Modules", "Public", "Readings", "Get-PSASignalReading.ps1");
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == leaf);
        var leafSource = await File.ReadAllTextAsync(leaf, token);
        Assert.Equal(leafSource.IndexOf("Get-PSASignalReading", StringComparison.Ordinal), editor.CaretOffset);
        Press(Key.OemMinus, PhysicalKey.Minus, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(vm.SelectedDocument, caller) && editor.CaretOffset == callOffset);
        Assert.True(caller.IsDirty);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.Equal(saved, await File.ReadAllTextAsync(files.CallerPath, token));

        Press(Key.F5, PhysicalKey.F5, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.TranscriptBlocks.Any(block => block.HasCommandText));
        Assert.Equal("Completed with 2 outputs and 0 errors.", runspace.StatusText);
        var reading = Assert.IsType<PSObject>(runspace.ResultRows[0]);
        Assert.Equal("North Ridge", reading.Properties["Station"].Value);
        Assert.Equal(-43, reading.Properties["SignalDb"].Value);
        Assert.Equal(location, await runspace.Session.TryGetFileSystemLocationAsync(LocationContext(), token));
        Assert.Equal(saved, await File.ReadAllTextAsync(files.CallerPath, token));
        Assert.True(caller.IsDirty);

        Press(Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => !caller.IsDirty);
        Assert.Equal(draft, await File.ReadAllTextAsync(files.CallerPath, token));

        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        const string prefix = "SignalSurvey\\Get-PSASignalReading -Station ";
        command.Text = prefix + "'South'";
        command.CaretIndex = command.Text.Length - 1;
        Assert.True(command.Focus());
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && runspace.CommandSuggestions.Any(row =>
            row.Item.CompletionText.Trim('\'') == "South Landing"));
        Press(Key.Tab, PhysicalKey.Tab);
        await UiTestHost.WaitForAsync(() => !popup.IsOpen && command.Text == prefix + "'South Landing'");
        Assert.Single(runspace.TranscriptBlocks, block => block.HasCommandText);
        if (usingModule)
        {
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            await UiTestHost.WaitForAsync(() => runspace.VisibleResultRows.Count == 2 && runspace.GroupedResultsTreeSource is not null);
            var results = runspace.GroupedResultsTreeSource!;
            results.Expand(new IndexPath(0));
            results.RowSelection!.SelectedIndex = new IndexPath(0, 0);
            await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?["Station"] == "North Ridge");
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "workspace-authoring-results.png", shell.ContentRoot)));
        }

        ProviderLocationContext LocationContext() => Assert.IsAssignableFrom<ProviderLocationContext>(runspace.Session.CaptureProviderLocationContext());
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
        }
    }
}
