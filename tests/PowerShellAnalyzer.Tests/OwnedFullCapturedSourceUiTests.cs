using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task FullCapturedSourceSurvivesADiskEditAndRunsBeyondTheExcerpt()
    {
        var source = "$reading = 2\r\n# Initial reading\n" +
            string.Concat(Enumerable.Range(3, 10).Select(line => $"# Calibration checkpoint {line}\r\n")) +
            "$reading += 40\r\n$reading\r\n";
        using var files = new ScriptFile(source);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var toggle = Button(window, "OwnedDebugSourceToggle");
        var runToCursor = Button(window, "OwnedDebugRunToCursor");
        var editor = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanToggleCapturedSource && toggle.Bounds.Width > 0 && editor.Excerpt?.MarkedLine == 1);
        var stop = debugger.StopId;
        var excerpt = Assert.IsType<OwnedSourceExcerpt>(editor.Excerpt);
        Assert.False(excerpt.IsFullSource);
        Assert.DoesNotContain("$reading += 40", editor.Text, StringComparison.Ordinal);
        Assert.Equal(new Size(640, 480), window.ClientSize);
        Assert.True(runToCursor.TranslatePoint(default, window) is { } left && toggle.TranslatePoint(default, window) is { } right &&
            left.X + runToCursor.Bounds.Width <= right.X && right.X + toggle.Bounds.Width < window.ClientSize.Width);

        await File.WriteAllTextAsync(files.Path, "throw 'source replaced on disk'\n", token);
        editor.CaretOffset = editor.Document.GetOffset(2, 7);
        Click(window, toggle);
        await UiTestHost.WaitForAsync(() => editor.Excerpt is { IsFullSource: true });
        Assert.True(editor.IsReadOnly);
        Assert.Equal(source, editor.Text);
        Assert.Equal(new RunToCursorPosition(2, 7), editor.GetCapturedCaretPosition());
        Assert.Equal("Show source excerpt", AutomationProperties.GetName(toggle));
        Assert.Equal(stop, debugger.StopId);
        Assert.Same(excerpt, debugger.SelectedFrame?.Excerpt);
        Assert.False(debugger.CaptureStopHistory()[0].Source!.IsFullSource);

        Click(window, toggle);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(editor.Excerpt, excerpt));
        Assert.Equal(new RunToCursorPosition(2, 7), editor.GetCapturedCaretPosition());
        Click(window, toggle);
        await UiTestHost.WaitForAsync(() => editor.Excerpt?.IsFullSource == true);
        Press(window, Key.Home, PhysicalKey.Home, RawInputModifiers.Alt);
        Assert.True(editor.Excerpt!.IsFullSource);
        Assert.Equal(new RunToCursorPosition(1, 1), editor.GetCapturedCaretPosition());

        Assert.True(editor.TextArea.Focus());
        var input = window.FindControl<TextBox>("OwnedDebugCapturedLineInput")!;
        var go = Button(window, "OwnedDebugCapturedLineGo");
        Press(window, Key.G, PhysicalKey.G, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        window.KeyTextInput("999");
        await UiTestHost.WaitForAsync(() => !go.IsEffectivelyEnabled);
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(input.IsFocused);
        Assert.Equal(stop, debugger.StopId);
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.True(editor.TextArea.IsFocused);
        Assert.Equal(new RunToCursorPosition(1, 1), editor.GetCapturedCaretPosition());
        Press(window, Key.G, PhysicalKey.G, RawInputModifiers.Control);
        window.KeyTextInput("13");
        await UiTestHost.WaitForAsync(() => go.IsEffectivelyEnabled);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-full-source-go-to-line-640.png", shell.ContentRoot)));
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.True(editor.TextArea.IsFocused);
        Assert.Equal(new RunToCursorPosition(13, 1), editor.GetCapturedCaretPosition());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-full-captured-source-640.png", shell.ContentRoot)));
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != stop && editor.Excerpt?.MarkedLine == 13);
        Assert.False(editor.Excerpt!.IsFullSource);
        Assert.StartsWith("Run to Cursor target reached", debugger.Notice, StringComparison.Ordinal);
        Assert.Equal("2", Assert.Single(debugger.Locals, local => local.Name == "reading").Value);
        Assert.DoesNotContain("replaced on disk", editor.Text, StringComparison.Ordinal);
        Press(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("42", debugger.Output, StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullSourceRejectsLateReadsAndDoesNotReserveTheStop(bool resume)
    {
        const string original = "'entry'\n'# one'\n'# two'\n'# three'\n'full text'\n";
        using var files = new ScriptFile(original);
        var reading = new TaskCompletionSource<(long Stop, int Frame, CancellationToken Token)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<OwnedDebuggerSourceCapture?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var launcher = new ControlledLauncher
        {
            CapturedSource = (stop, index, token) => { reading.SetResult((stop, index, token)); return reply.Task; }
        };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var cancellation = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, cancellation);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(cancellation);
        var frame = new DebugCallStackFrameInfo(0, "Execution", files.Path, 1, 1, "", []) { DataTips = new(original, []) };
        var caller = frame with { Index = 1, FunctionName = "Caller" };
        launcher.SendStop(new DebugStopInfo(files.Path, 1, 1, "Execution", "", 0, [], [frame, caller], []) { StopId = 88 });
        await UiTestHost.WaitForAsync(() => debugger.CanToggleCapturedSource);
        var captured = debugger.SourceExcerpt;
        var pending = debugger.ToggleCapturedSourceAsync();
        var started = await reading.Task.WaitAsync(cancellation);
        Assert.Equal((88L, 0), (started.Stop, started.Frame));
        Assert.True(debugger.CanResume);
        Assert.False(debugger.CanToggleCapturedSource);
        if (resume)
        {
            Press(window, Key.F10, PhysicalKey.F10);
            Assert.Equal(88L, await launcher.ResumeId.Task.WaitAsync(cancellation));
            launcher.ResumeOutcome.SetResult(true);
            await UiTestHost.WaitForAsync(() => debugger.StopId is null);
        }
        else
        {
            debugger.SelectedFrame = debugger.Frames[1];
            debugger.SelectedFrame = debugger.Frames[0];
            Assert.Same(captured, debugger.SourceExcerpt);
        }
        Assert.True(started.Token.IsCancellationRequested);
        reply.SetResult(new(original));
        Assert.Null(await pending);
        Assert.False(debugger.IsFullCapturedSource);
        Assert.Equal(resume ? null : captured, debugger.SourceExcerpt);
    }

    [Fact]
    public void FullCapturedSourceDeclinesOverLimitCapturesWithoutClipping()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Null(OwnedSourceExcerpt.FromFullCapture(new string('x', OwnedDebuggerSourceCapture.CharacterLimit + 1), 1, true, 1, token));
        Assert.Null(OwnedSourceExcerpt.FromFullCapture(new string('\n', OwnedSourceExcerpt.FullSourceLineLimit), 1, true, 1, token));
        Assert.Null(OwnedSourceExcerpt.FromFullCapture(new string('x', OwnedSourceExcerpt.FullSourceLineLengthLimit + 1), 1, true, 1, token));
        const string mixed = "first\rsecond\n\U0001F44D\r\n";
        var full = Assert.IsType<OwnedSourceExcerpt>(OwnedSourceExcerpt.FromFullCapture(mixed, 3, true, 2, token));
        Assert.Null(full.MarkedColumn);
        Assert.Same(mixed, full.Text);
        Assert.True(full.IsFullSource);
        Assert.False(full.HasClippedLines);
    }
}
