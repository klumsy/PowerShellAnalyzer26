using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class HistoryScriptBuilderUiTests
{
    [AvaloniaFact]
    public async Task CreatesTheReviewedDraftFromRealReplCommandsWithoutSavingOrRerunningThem()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var owner = shell.ViewModel;
        var runspace = owner.SelectedRunspace!;
        var oldDocument = owner.SelectedDocument!;
        oldDocument.Text = "# Keep my original draft";
        const string first = "$baseline = 38";
        const string middle = "'do not keep this experiment'";
        const string last = "[pscustomobject]@{\n    Station = 'North relay'\n    Reading = $baseline + 4\n}";
        foreach (var input in new[] { first, middle, last })
        {
            runspace.CommandText = input;
            await owner.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        }
        runspace.AddCommandToHistory("'debug expression'", isDebugger: true);
        runspace.CommandText = "Get-Process -Name";
        var priorRequest = runspace.LatestExecutionRequestId;
        var transcript = runspace.TranscriptBlocks.Count;

        var builder = Open(window);
        builder.Width = 700;
        var query = builder.FindControl<TextBox>("BuilderQuery")!;
        var preview = builder.FindControl<TextBox>("BuilderPreview")!;
        var create = builder.FindControl<Button>("CreateHistoryScriptButton")!;
        var list = builder.FindControl<ListBox>("BuilderList")!;
        Assert.True(query.IsFocused);
        Assert.False(create.IsEnabled);
        Assert.Equal([first, middle, last], list.Items.Cast<HistoryScriptRow>().Select(row => row.Text).ToArray());
        await ClickRowAsync(3);
        query.Text = "= 38";
        await ClickRowAsync(1);
        var exact = first + Environment.NewLine + Environment.NewLine + last + Environment.NewLine;
        Assert.Equal(exact, preview.Text);
        query.Text = "";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(builder, "history-script-builder-700.png", shell.ContentRoot)));
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var area = window.FindControl<DocumentAreaView>("DocumentArea")!;
        await UiTestHost.WaitForAsync(() => !builder.IsVisible && !ReferenceEquals(owner.SelectedDocument, oldDocument) && area.ActiveEditorHasFocus());
        var draft = owner.SelectedDocument!;
        Assert.True(draft.IsDirty);
        Assert.Null(draft.SourcePath);
        Assert.Equal(exact, draft.Text);
        Assert.Equal("# Keep my original draft", oldDocument.Text);
        Assert.Equal(priorRequest, runspace.LatestExecutionRequestId);
        Assert.Equal(transcript, runspace.TranscriptBlocks.Count);
        Assert.Equal("Get-Process -Name", runspace.CommandText);

        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var clean = owner.SelectedRunspace!;
        await owner.RunDocumentCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !clean.IsBusy && clean.ConsoleTranscript.Contains("North relay", StringComparison.Ordinal));
        Assert.Contains("42", clean.ConsoleTranscript);

        async Task ClickRowAsync(int number)
        {
            await UiTestHost.WaitForAsync(() => FindCheckBox() is not null);
            var check = FindCheckBox()!;
            var point = check.TranslatePoint(new Point(12, check.Bounds.Height / 2), builder)!.Value;
            builder.MouseDown(point, MouseButton.Left);
            builder.MouseUp(point, MouseButton.Left);
            Assert.True(check.IsChecked);

            CheckBox? FindCheckBox() => list.GetVisualDescendants().OfType<CheckBox>()
                .FirstOrDefault(box => box.DataContext is HistoryScriptRow row && row.Number == number);
        }
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesCancelsTheReviewedSelection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var first = owner.SelectedRunspace!;
        first.AddCommandToHistory("'first session'");
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var second = owner.SelectedRunspace!;
        second.AddCommandToHistory("'second session'");
        var count = owner.Documents.Count;
        var builder = Open(shell.Window);
        var model = Assert.IsType<HistoryScriptBuilderViewModel>(builder.DataContext);
        var reviewed = Assert.Single(model.VisibleRows);
        Assert.Equal("'second session'", reviewed.Text);
        reviewed.Included = true;
        owner.SelectedRunspace = first;
        Assert.False(builder.IsVisible);
        Assert.Equal(count, owner.Documents.Count);
    }

    private static HistoryScriptBuilderWindow Open(Window window)
    {
        window.FindControl<MenuItem>("HistoryScriptBuilderMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(window.OwnedWindows.OfType<HistoryScriptBuilderWindow>());
    }
}
