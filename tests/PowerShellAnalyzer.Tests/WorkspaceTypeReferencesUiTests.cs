using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceTypeReferencesUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FindsTheMatchingOverloadAndNavigatesToTheExactCallerUnlessTheModuleChanged(bool staleModule)
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        var token = TestContext.Current.CancellationToken;
        var fixture = Path.Combine(TestPaths.FindRepoRoot(), "scripts", "TypeReferencesDemo");
        var module = await CopyAsync("RelaySamples.psm1");
        var morning = await CopyAsync("Morning.ps1");
        var evening = await CopyAsync("Evening.ps1");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(files.Root, token);
        await vm.OpenDocumentFromPathAsync(morning.Path!, token);
        var draft = vm.SelectedDocument!;
        draft.Text = morning.Text.Replace("Report(3)", "Report(5)", StringComparison.Ordinal);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        await UiTestHost.WaitForAsync(() => editor.Text == draft.Text);
        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = editor.Text.IndexOf("Report(5)", StringComparison.Ordinal) + 2;

        window.KeyPress(Key.F12, RawInputModifiers.Shift, PhysicalKey.F12, null);
        window.KeyRelease(Key.F12, RawInputModifiers.None, PhysicalKey.F12, null);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<WorkspaceReferencesWindow>().Any(picker => picker.IsVisible));
        var dialog = Assert.Single(window.OwnedWindows.OfType<WorkspaceReferencesWindow>());
        var list = dialog.FindControl<ListBox>("ReferenceList")!;
        await UiTestHost.WaitForAsync(() => list.ItemCount == 3);
        Assert.Contains("PsaRelaySample.Report", dialog.FindControl<TextBlock>("ReferenceHeading")!.Text);
        var rows = list.Items.Cast<WorkspaceReference>().ToArray();
        Assert.Equal(["Member declaration", "Member reference", "Member reference"], rows.Select(row => row.Kind));
        Assert.Contains(rows, row => row.Source.Text == draft.Text && row.Preview.Contains("Report(5)", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row.Preview.Contains("calibration", StringComparison.Ordinal));
        var selected = Assert.Single(rows, row => row.Source.Path == evening.Path);
        list.SelectedItem = selected;
        Assert.True(list.Focus());
        if (staleModule) await File.AppendAllTextAsync(module.Path!, "\n# Module edited after Find References", token);
        else Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "workspace-type-references.png", shell.ContentRoot)));

        dialog.FindControl<Button>("OpenReferenceButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (staleModule)
        {
            await UiTestHost.WaitForAsync(() => dialog.FindControl<TextBlock>("ReferenceStatus")!.Text?.Contains(
                "source or runspace changed", StringComparison.Ordinal) == true);
            Assert.Same(draft, vm.SelectedDocument);
            Assert.DoesNotContain(vm.Documents, document => document.SourcePath == evening.Path);
            dialog.Close();
            return;
        }

        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && vm.SelectedDocument?.SourcePath == evening.Path);
        var target = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        await UiTestHost.WaitForAsync(() => target.SelectedText == "Report" && target.SelectionStart == selected.Offset);
        Assert.True(target.TextArea.IsFocused);
        Assert.True(draft.IsDirty);
        Assert.Equal(morning.Text, await File.ReadAllTextAsync(morning.Path!, token));
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        async Task<WorkspaceSource> CopyAsync(string name) =>
            await files.WriteAsync(name, await File.ReadAllTextAsync(Path.Combine(fixture, name), token));
    }
}
