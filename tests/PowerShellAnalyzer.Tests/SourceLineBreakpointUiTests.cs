using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceLineBreakpointUiTests
{
    [AvaloniaFact]
    public async Task TracepointEditorKeepsQuotedCommasAndRendersALiveCaptureMessage()
    {
        var token = TestContext.Current.CancellationToken;
        var scratch = Directory.CreateTempSubdirectory("psa-template-trace-");
        try
        {
            const string source = """
                #region @1 Inspect relay samples
                $station = [pscustomobject]@{ Name = 'North relay' }
                foreach ($reading in 84, 112) {
                    $data = @{ 'primary, west' = $reading }
                    Write-Output "Sample $reading ms"
                }
                #endregion
                """;
            var path = Path.Combine(scratch.FullName, "RelaySamples.ps1");
            await File.WriteAllTextAsync(path, source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(scratch.FullName);
            var window = shell.Window;
            window.Width = 1160;
            window.Height = 770;
            await shell.ViewModel.OpenDocumentFromPathAsync(path, token);
            var runspace = Assert.Single(shell.ViewModel.Runspaces);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = editor.Document.GetLineByNumber(5).Offset;
            Press(window, Key.F9, RawInputModifiers.Alt);
            var gutter = Gutter(editor);
            await UiTestHost.WaitForAsync(() => gutter.ContextMenu?.IsOpen == true);
            Choose(gutter.ContextMenu!, "SourceAddTracepoint");
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<TracepointWindow>().Any(candidate => candidate.IsVisible));
            var dialog = Assert.Single(window.OwnedWindows.OfType<TracepointWindow>(), candidate => candidate.IsVisible);
            var message = Find<TextBox>(dialog, "TracepointMessageInput");
            var captures = Find<TextBox>(dialog, "TracepointVariablesInput");
            var template = Find<CheckBox>(dialog, "TracepointUsePlaceholders");
            var apply = Find<Button>(dialog, "ApplyTracepointButton");
            captures.Text = "$station.Name, $data['primary, west']";
            template.IsChecked = true;
            message.Text = "{0}: {2} ms";
            Click(apply);
            await UiTestHost.WaitForAsync(() => Find<TextBlock>(dialog, "TracepointError").IsVisible && message.IsFocused);
            Assert.Empty(runspace.Session.GetBreakpointSnapshot());
            message.Text = "{0}: {1} ms";
            Click(apply);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.Breakpoints.Count == 1);
            var definition = Assert.Single(runspace.Breakpoints).Tracepoint;
            Assert.True(definition!.UseCapturePlaceholders);
            Assert.Equal(new[] { "$station.Name", "$data['primary, west']" }, definition.Variables);

            await shell.ViewModel.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.TraceCaptures.Count == 2);
            Assert.False(runspace.IsDebuggerStopped);
            Assert.Equal(new[] { "North relay: 84 ms", "North relay: 112 ms" }, runspace.TraceCaptures.Select(hit => hit.Description));
            Assert.Equal(new object[] { "Sample 84 ms", "Sample 112 ms" }, runspace.ResultRows);
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            runspace.IsTraceResultsMode = true;
            runspace.SelectedTraceCapture = runspace.TraceCaptures[1];
            const string capturedPath = "$data['primary, west']";
            await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<DataGrid>()
                .Any(values => values is { Name: "TraceValuesGrid", IsEffectivelyVisible: true } &&
                    values.GetVisualDescendants().OfType<TextBlock>()
                        .Any(cell => cell.Text == capturedPath && Equals(ToolTip.GetTip(cell), capturedPath))));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "tracepoint-stored-path-captures.png", shell.ContentRoot)));
        }
        finally { scratch.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task SourceMenuCreatesEditsAndTogglesExactRulesOnTheSameLine()
    {
        var token = TestContext.Current.CancellationToken;
        var scratch = Directory.CreateTempSubdirectory("psa-source-rules-");
        try
        {
            const string source = "# Harbor telemetry\nforeach ($reading in 1..3) {\n    \"reading:$reading\"\n}\n";
            var path = Path.Combine(scratch.FullName, "HarborReadings.ps1");
            await File.WriteAllTextAsync(path, source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(scratch.FullName);
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Width = 1200;
            window.Height = 820;
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;
            var runspace = Assert.Single(vm.Runspaces);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            var gutter = Gutter(editor);
            var text = editor.TextArea.TextView;
            await UiTestHost.WaitForAsync(() => text.VisualLinesValid && text.GetVisualLine(3) is not null);
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = 0;

            var row = text.GetVisualLine(3)!;
            var pointer = gutter.TranslatePoint(new Point(7, row.VisualTop - text.VerticalOffset + 4), window)!.Value;
            window.MouseDown(pointer, MouseButton.Right);
            window.MouseUp(pointer, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => gutter.ContextMenu?.IsOpen == true);
            var menu = gutter.ContextMenu!;
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.Header?.ToString()?.StartsWith("Line 3 ", StringComparison.Ordinal) == true);
            Choose(menu, "SourceAddStopRule");
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<BreakpointConditionWindow>().Any());
            var condition = Assert.Single(window.OwnedWindows.OfType<BreakpointConditionWindow>());
            Assert.Equal("runspace1 / HarborReadings.ps1:3", Find<TextBlock>(condition, "ConditionLocation").Text);
            Assert.Equal(0, editor.CaretOffset);
            Assert.Empty(runspace.Breakpoints);
            Find<TextBox>(condition, "ConditionInput").Text = "Write-Output 2";
            Click(Find<Button>(condition, "ApplyConditionButton"));
            await UiTestHost.WaitForAsync(() => Find<TextBlock>(condition, "ConditionError").IsVisible);
            Assert.Empty(runspace.Session.GetBreakpointSnapshot());
            Find<TextBox>(condition, "ConditionInput").Text = "$reading -eq 2";
            Find<ComboBox>(condition, "HitModePicker").SelectedIndex = 1;
            Find<TextBox>(condition, "HitCountInput").Text = "2";
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(condition, "source-line-stop-rule.png", shell.ContentRoot)));
            Click(Find<Button>(condition, "ApplyConditionButton"));
            await UiTestHost.WaitForAsync(() => !condition.IsVisible && runspace.Breakpoints.Count == 1);
            var stop = Assert.Single(runspace.Breakpoints);
            Assert.Equal(new BreakpointHitFilter(BreakpointHitMode.Exactly, 2), stop.HitFilter);

            editor.CaretOffset = editor.Document.GetLineByNumber(3).Offset;
            menu = await OpenAtCaretAsync();
            Choose(menu, "SourceAddTracepoint");
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<TracepointWindow>().Any());
            var traceEditor = Assert.Single(window.OwnedWindows.OfType<TracepointWindow>());
            Assert.Single(runspace.Breakpoints);
            Find<TextBox>(traceEditor, "TracepointMessageInput").Text = "Harbor reading";
            Find<TextBox>(traceEditor, "TracepointVariablesInput").Text = "reading";
            Click(Find<Button>(traceEditor, "ApplyTracepointButton"));
            await UiTestHost.WaitForAsync(() => !traceEditor.IsVisible && document.MixedBreakpointLines.SequenceEqual([3]));
            var trace = Assert.Single(runspace.Breakpoints, point => point.IsTracepoint);
            Assert.True(document.HasStoppingBreakpoints && document.HasTracepoints);
            Assert.Contains("breakpoint and tracepoint", AutomationProperties.GetHelpText(UiTestHost.FindRequiredDescendant<TextBlock>(window, "EditorCaretStatus")));

            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.CurrentDebuggerStop?.Line == 3 && runspace.TraceCaptures.Count == 2);
            Assert.Equal(stop.Id, Assert.Single(runspace.CurrentDebuggerStop!.Breakpoints).Id);
            Assert.Equal("2", Assert.Single(runspace.TraceCaptures[1].Values).DisplayValue);
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
            runspace.IsTraceResultsMode = true;
            runspace.SelectedTraceCapture = runspace.TraceCaptures[1];
            Find<ToggleButton>(window, "InspectorDebuggerModeButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => UiTestHost.FindRequiredDescendant<DataGrid>(window, "TraceCaptureGrid").IsEffectivelyVisible);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "source-line-stop-and-trace.png", shell.ContentRoot)));
            await vm.StartOrContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.TraceCaptures.Count == 3);

            menu = await OpenAtCaretAsync();
            var traceMenu = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == $"SourceRule{trace.Id}");
            Choose(menu, "SourceToggleRule", traceMenu);
            await UiTestHost.WaitForAsync(() => !trace.Enabled && stop.Enabled);
            menu = await OpenAtCaretAsync();
            traceMenu = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == $"SourceRule{trace.Id}");
            Choose(menu, "SourceEditRule", traceMenu);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<TracepointWindow>().Any());
            traceEditor = Assert.Single(window.OwnedWindows.OfType<TracepointWindow>());
            Assert.False(Find<Button>(traceEditor, "RemoveTracepointButton").IsVisible);
            Find<TextBox>(traceEditor, "TracepointMessageInput").Text = "Confirmed reading";
            Click(Find<Button>(traceEditor, "ApplyTracepointButton"));
            await UiTestHost.WaitForAsync(() => !traceEditor.IsVisible && trace.Tracepoint?.Message == "Confirmed reading");
            Assert.False(trace.Enabled);
            Assert.True(stop.Enabled);
            Assert.True(editor.TextArea.Focus());
            Press(window, Key.F9, RawInputModifiers.None);
            await UiTestHost.WaitForAsync(() => runspace.Breakpoints.Count == 1 && document.MixedBreakpointLines.Count == 0);
            Assert.Same(trace, Assert.Single(runspace.Breakpoints));
            Assert.Equal(new[] { 3 }, document.TracepointLines);

            async Task<ContextMenu> OpenAtCaretAsync()
            {
                Assert.True(editor.TextArea.Focus());
                Press(window, Key.F9, RawInputModifiers.Alt);
                await UiTestHost.WaitForAsync(() => gutter.ContextMenu?.IsOpen == true);
                return gutter.ContextMenu!;
            }
        }
        finally { scratch.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task EditingTheDraftAfterOpeningTheModalDoesNotArmAStaleLine()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        document.Text = "$reading = 12\n$reading\n";
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var gutter = Gutter(editor);
        Assert.True(editor.TextArea.Focus());
        Press(window, Key.F9, RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => gutter.ContextMenu?.IsOpen == true);
        Choose(gutter.ContextMenu!, "SourceAddTracepoint");
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<TracepointWindow>().Any());
        var dialog = Assert.Single(window.OwnedWindows.OfType<TracepointWindow>());
        document.Text = "# Different source and line positions\n" + document.Text;
        Click(Find<Button>(dialog, "ApplyTracepointButton"));
        await UiTestHost.WaitForAsync(() => Find<TextBlock>(dialog, "TracepointError").IsVisible);
        Assert.Contains("context changed", Find<TextBlock>(dialog, "TracepointError").Text);
        Assert.Empty(runspace.Session.GetBreakpointSnapshot());
        Click(Find<Button>(dialog, "CancelTracepointButton"));

        Assert.True(editor.TextArea.Focus());
        editor.CaretOffset = editor.Document.GetLineByNumber(2).Offset;
        Press(window, Key.F9, RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => gutter.ContextMenu?.IsOpen == true);
        Choose(gutter.ContextMenu!, "SourceAddTracepoint");
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<TracepointWindow>().Any(candidate => candidate.IsVisible));
        dialog = Assert.Single(window.OwnedWindows.OfType<TracepointWindow>(), candidate => candidate.IsVisible);
        var variables = Find<TextBox>(dialog, "TracepointVariablesInput");
        variables.Text = "reading.ToString()";
        Click(Find<Button>(dialog, "ApplyTracepointButton"));
        await UiTestHost.WaitForAsync(() => Find<TextBlock>(dialog, "TracepointError").IsVisible);
        Assert.Empty(runspace.Session.GetBreakpointSnapshot());
        variables.Text = "reading";
        Click(Find<Button>(dialog, "ApplyTracepointButton"));
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && runspace.Breakpoints.Count == 1);
        Assert.Equal([2], document.TracepointLines);
        Assert.False(File.Exists(document.WorkingCopyPath));
    }

    [AvaloniaFact]
    public async Task ReloadAndRestartKeepBothRulesOnTheVerifiedMovedStatement()
    {
        var folder = Directory.CreateTempSubdirectory("psa-mixed-rule-reload-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var profile = Path.Combine(folder.FullName, "Profile");
            var path = Path.Combine(folder.FullName, "Moved.ps1");
            const string source = "$reading = 8\nWrite-Output $reading\n'finished'\n";
            await File.WriteAllTextAsync(path, source, token);
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile, persistBreakpoints: true))
            {
                var owner = shell.ViewModel;
                await owner.OpenDocumentFromPathAsync(path, token);
                var doc = owner.SelectedDocument!;
                var runspace = Assert.Single(owner.Runspaces);
                Assert.Null(await owner.AddSourceLineBreakpointAsync(owner.CaptureSourceLineBreakpointTarget(doc, 2)!, new("$reading -eq 8")));
                Assert.Null(await owner.AddSourceLineBreakpointAsync(owner.CaptureSourceLineBreakpointTarget(doc, 2)!,
                    new(Tracepoint: new("retained", ["reading"]))));
                var ids = runspace.Breakpoints.Select(point => point.Id).Order().ToArray();
                var revised = "# Inserted above both breakpoint rules\n" + source;
                await File.WriteAllTextAsync(path, revised, token);
                await owner.RevertSelectedDocumentCommand.ExecuteAsync(null);
                Assert.Equal(revised, doc.Text);
                Assert.Equal([3], doc.MixedBreakpointLines);
                Assert.Equal(ids, runspace.Session.GetBreakpointSnapshot().Select(point => point.Id).Order());
                Assert.All(runspace.Breakpoints, point => Assert.True(point.Line == 3 && !point.IsPending && !point.IsUnbound));
                await owner.FlushProfileWritesAsync();
            }

            await using var reopened = await UiTestHost.LaunchMainWindowAsync(profile, persistBreakpoints: true);
            await reopened.ViewModel.OpenDocumentFromPathAsync(path, token);
            var points = Assert.Single(reopened.ViewModel.Runspaces).Breakpoints;
            Assert.Equal([3], reopened.ViewModel.SelectedDocument!.MixedBreakpointLines);
            Assert.Equal("$reading -eq 8", Assert.Single(points, point => !point.IsTracepoint).Condition);
            Assert.Equal("retained", Assert.Single(points, point => point.IsTracepoint).Tracepoint!.Message);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static Control Gutter(TextEditor editor) => Assert.Single(editor.TextArea.LeftMargins.OfType<Control>(), margin => margin.Name == "EditorMarkerGutter");
    private static T Find<T>(Window window, string name) where T : Control => window.FindControl<T>(name)!;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Choose(ContextMenu menu, string name, MenuItem? parent = null)
    {
        var item = Assert.Single((parent?.Items ?? menu.Items).OfType<MenuItem>(), entry => entry.Name == name);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers)
    {
        window.KeyPress(key, modifiers, PhysicalKey.F9, null);
        window.KeyRelease(key, modifiers, PhysicalKey.F9, null);
    }
}
