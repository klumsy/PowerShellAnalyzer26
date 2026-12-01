using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public void RunToCursorRebasesAClippedExcerptWithoutGivingAnArchivedExcerptAuthority()
    {
        var editor = new OwnedCapturedSourceEditor();
        var source = "one\ntwo\nthree\n" + new string(' ', 300) + "$reading += 20\nafter\n";
        var excerpt = OwnedSourceExcerpt.FromCapture(source, 4, isExecution: true, targetColumn: 301)!;
        Assert.True(excerpt.HasClippedLines && excerpt.ExcerptColumn < 301);
        editor.Excerpt = excerpt;
        Assert.Equal(new RunToCursorPosition(4, 301), editor.GetCapturedCaretPosition());
        editor.CaretOffset = editor.Document.GetOffset(1, 2);
        Assert.Equal(new RunToCursorPosition(2, 2), editor.GetCapturedCaretPosition());
        editor.Excerpt = excerpt.AsHistorical();
        Assert.Null(editor.GetCapturedCaretPosition());
    }

    [AvaloniaFact]
    public async Task PrivateRunToCursorUsesTheCapturedCaretAndReportsItsExactStatement()
    {
        using var files = new ScriptFile("$reading = 1\r\n$reading += 2; $reading += 20\r\n# not executable\r\n$reading += 4\r\n$reading\r\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var workbench = shell.ViewModel.SelectedRunspace!;
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var action = Button(window, "OwnedDebugRunToCursor");
        var editor = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
        var title = window.FindControl<TextBlock>("OwnedDebugExecutionLocation")!;
        Assert.False(action.IsEffectivelyVisible);

        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanRunToCapturedCursor && action.IsEffectivelyVisible);
        var entry = debugger.StopId;
        await UiTestHost.WaitForAsync(() => editor.Excerpt?.MarkedLine == 1 && action.Bounds.Width > 0);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(title.TranslatePoint(default, window) is { } left && action.TranslatePoint(default, window) is { } right &&
            left.X + title.Bounds.Width <= right.X && right.X + action.Bounds.Width < window.ClientSize.Width);
        Assert.True(editor.TextArea.Focus());
        Shortcut();
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.Notice.Contains("different executable statement", StringComparison.Ordinal));
        Assert.Equal(entry, debugger.StopId);

        editor.CaretOffset = editor.Document.GetOffset(2, 20);
        Shortcut();
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry &&
            debugger.SourceExcerpt is { MarkedLine: 2, MarkedColumn: 16 });
        Assert.StartsWith("Run to Cursor target reached", debugger.Notice, StringComparison.Ordinal);
        Assert.Equal("3", Assert.Single(debugger.Locals, local => local.Name == "reading").Value);
        Assert.Equal("Run to Cursor target reached", debugger.CaptureStopHistory()[0].Reason);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-run-to-cursor-640.png", shell.ContentRoot)));

        var firstTarget = debugger.StopId;
        editor.CaretOffset = editor.Document.GetOffset(4, 6);
        Click(window, action);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != firstTarget && debugger.SourceExcerpt?.MarkedLine == 4);
        Assert.Equal("23", Assert.Single(debugger.Locals, local => local.Name == "reading").Value);
        Assert.False(workbench.IsDebuggerStopped);
        Assert.Empty(workbench.Session.GetBreakpointSnapshot());

        Click(window, Button(window, "OwnedDebugContinue"));
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed" && !action.IsEffectivelyVisible);
        Assert.Contains("27", debugger.Output, StringComparison.Ordinal);

        void Shortcut() => window.KeyPress(Key.F10, RawInputModifiers.Control, PhysicalKey.F10, null);
    }
}
