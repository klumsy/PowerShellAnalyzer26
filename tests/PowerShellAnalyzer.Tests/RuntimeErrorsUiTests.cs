using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class RuntimeErrorsUiTests
{
    [AvaloniaTheory]
    [InlineData("open")]
    [InlineData("edited-draft")]
    [InlineData("closed")]
    [InlineData("edited-on-disk")]
    public async Task InspectErrorsInCollapsedHistoryAndOnlyNavigateToMatchingSource(string sourceState)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        const string text = """
            function Read-Relay {
                Write-Error 'Telemetry timeout' -ErrorId TelemetryTimeout -Category ResourceUnavailable
            }
            Read-Relay
            Write-Error 'Retry budget exceeded' -ErrorId RetryBudgetExceeded -Category LimitsExceeded
            """;
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.CallerPath, text, token);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var window = shell.Window;
        await owner.OpenFolderAsync(files.Root, token);
        await owner.OpenDocumentFromPathAsync(files.CallerPath, token);
        var source = owner.SelectedDocument!;
        var other = owner.Documents.First(document => !ReferenceEquals(document, source));
        var runspace = owner.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ProviderItems.Count > 0);
        await owner.RunDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy &&
            runspace.TranscriptBlocks.Any(row => row.RuntimeErrorsLabel == "Errors 2"));
        var block = Assert.Single(runspace.TranscriptBlocks, row => row.HasRuntimeErrors);
        block.IsExpanded = false;
        if (sourceState == "edited-draft")
            source.Text = text.Replace("'Telemetry timeout'", "'Different draft'", StringComparison.Ordinal);
        if (sourceState is "closed" or "edited-on-disk")
        {
            await owner.CloseDocumentCommand.ExecuteAsync(source);
            Assert.DoesNotContain(source, owner.Documents);
        }
        if (sourceState == "edited-on-disk")
            await File.WriteAllTextAsync(files.CallerPath, "# Replaced after execution\n" + text, token);
        owner.SelectedDocument = other;
        await UiTestHost.WaitForAsync(() => ErrorButton() is { Bounds.Width: > 0 });
        var errors = ErrorButton()!;
        Assert.Equal("Errors 2", errors.Content);
        Assert.True(errors.Focus());
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<RuntimeErrorsWindow>().Any());
        Assert.False(block.IsExpanded);
        var dialog = Assert.Single(window.OwnedWindows.OfType<RuntimeErrorsWindow>());
        var model = Assert.IsType<RuntimeErrorsViewModel>(dialog.DataContext);
        var list = dialog.FindControl<ListBox>("RuntimeErrorList")!;
        await UiTestHost.WaitForAsync(() => list.IsKeyboardFocusWithin);
        Assert.Equal(2, model.Errors.Count);
        Assert.Contains("TelemetryTimeout", model.SelectedError!.Identifier);
        list.SelectedIndex = 1;
        Assert.Contains("RetryBudgetExceeded", model.SelectedError!.Identifier);
        list.SelectedIndex = 0;
        var preview = dialog.FindControl<OwnedCapturedSourceEditor>("RuntimeErrorSource")!;
        await UiTestHost.WaitForAsync(() => preview.Excerpt?.MarkedLine == 4);
        Assert.Equal("Read-Relay", preview.Text);
        Assert.True(preview.IsReadOnly);
        var go = dialog.FindControl<Button>("RuntimeErrorGoToSource")!;
        await UiTestHost.WaitForAsync(() => go.IsEnabled && go.Bounds.Width > 0);
        Click(dialog, dialog.FindControl<Button>("RuntimeErrorCopy")!);
        await UiTestHost.WaitForAsync(() => model.Status.Contains("Copied", StringComparison.Ordinal));
        var copied = await dialog.Clipboard!.TryGetTextAsync();
        Assert.Contains("TelemetryTimeout", copied);
        Assert.Contains("Read-Relay", copied);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "runtime-errors-workbench.png", shell.ContentRoot)));
        Click(dialog, go);
        if (sourceState is "edited-draft" or "edited-on-disk")
        {
            await UiTestHost.WaitForAsync(() => model.Status.Contains("live source changed", StringComparison.Ordinal));
            Assert.Same(other, owner.SelectedDocument);
            Assert.Equal("Read-Relay", preview.Text);
            Assert.True(dialog.IsVisible);
            dialog.Close();
        }
        else
        {
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && owner.SelectedDocument?.SourcePath == files.CallerPath);
            var target = owner.SelectedDocument!;
            if (sourceState == "open") Assert.Same(source, target);
            else Assert.NotSame(source, target);
            Assert.Equal((4, 1), (target.CaretLine, target.CaretColumn));
        }

        Button? ErrorButton() => window.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.Name == "TranscriptRuntimeErrorsButton" && button.IsEffectivelyVisible &&
                ReferenceEquals(button.DataContext, block));

        static void Click(Window parent, Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), parent)!.Value;
            parent.MouseDown(point, MouseButton.Left);
            parent.MouseUp(point, MouseButton.Left);
        }
    }
}
