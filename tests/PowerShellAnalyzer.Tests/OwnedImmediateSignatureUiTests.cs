using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    public async Task PrivateImmediateCompletesAndEvaluatesInTheSelectedCallerScope()
    {
        using var files = new ScriptFile(CallerCommandCompletionTests.Source);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        await ToggleLineAsync(shell.ViewModel, CallerCommandCompletionTests.StopLine);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        await debugger.ResumeAsync(DebugResumeActionKind.Continue);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.SelectedFrame?.Line == CallerCommandCompletionTests.StopLine);
        var execution = debugger.SelectedFrame;
        var caller = Assert.Single(debugger.Frames, frame => frame.FunctionName == "Invoke-PsaCaller");
        var stop = debugger.StopId;
        debugger.SelectedFrame = caller;
        Press(window, Key.I, PhysicalKey.I, RawInputModifiers.Control | RawInputModifiers.Alt);
        var input = window.FindControl<TextBox>("OwnedDebugImmediateInput")!;
        var output = window.FindControl<TextBox>("OwnedDebugImmediateOutput")!;
        var signature = window.FindControl<Popup>("OwnedDebugImmediateSignaturePopup")!;
        var completion = window.FindControl<Popup>("OwnedDebugImmediateSuggestions")!;
        var card = window.FindControl<CommandSignatureCard>("OwnedDebugImmediateSignatureCard")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        input.Text = "ReadProbe -Sta 'Coast'";
        input.CaretIndex = "ReadProbe -Sta".Length;
        RequestSignature(window);
        await UiTestHost.WaitForAsync(() => signature.IsOpen && card.Bounds.Width > 0 &&
            card.DataContext is CommandSignatureViewModel { ActiveParameterLabel: "-StationId" });
        Assert.Contains("Caller frame", Assert.IsType<CommandSignatureViewModel>(card.DataContext).Origin);
        var stackHeading = window.FindControl<TextBlock>("OwnedDebugCallStackHeading")!;
        Assert.True(stackHeading.Bounds.Width >= 60, "Call Stack heading should not be truncated at 640 DIP.");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-immediate-caller-signature-640.png", shell.ContentRoot)));
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => completion.IsOpen && !signature.IsOpen);
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("ReadProbe -StationId 'Coast'", input.Text);
        Assert.Empty(debugger.ImmediateTranscript);
        Assert.Equal(stop, debugger.StopId);

        input.Text = "ReadProbe -StationId 'NorOld'";
        input.CaretIndex = "ReadProbe -StationId 'Nor".Length;
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => completion.IsOpen);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-immediate-caller-value.png", shell.ContentRoot)));
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("ReadProbe -StationId 'North'", input.Text);
        Assert.Empty(debugger.ImmediateTranscript);
        Assert.Equal(stop, debugger.StopId);
        Press(window, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && output.Text?.Contains("caller:North", StringComparison.Ordinal) == true);
        Assert.Same(caller, debugger.SelectedFrame);
        Assert.Equal(stop, debugger.StopId);
        debugger.SelectedFrame = execution;
        await debugger.ResumeAsync(DebugResumeActionKind.Continue);
        await UiTestHost.WaitForAsync(() => debugger.Status == "Completed");
        Assert.Contains("callee:42", debugger.Output);
    }

    [AvaloniaFact]
    public async Task OwnedImmediateSignatureTracksArgumentsAndHandsOffToCompletionWithoutEvaluating()
    {
        using var files = new ScriptFile("Import-Module Microsoft.PowerShell.Management\n'After the pause'\n");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Press(window, Key.F10, PhysicalKey.F10);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry);

        Press(window, Key.I, PhysicalKey.I, RawInputModifiers.Control | RawInputModifiers.Alt);
        var input = window.FindControl<TextBox>("OwnedDebugImmediateInput")!;
        var popup = window.FindControl<Popup>("OwnedDebugImmediateSignaturePopup")!;
        var completion = window.FindControl<Popup>("OwnedDebugImmediateSuggestions")!;
        var card = window.FindControl<CommandSignatureCard>("OwnedDebugImmediateSignatureCard")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        const string prefix = "Get-Process -Name 'pws";
        const string suffix = "' -Mod";
        window.KeyTextInput(prefix + suffix);
        input.CaretIndex = prefix.Length;
        var stop = debugger.StopId;
        RequestSignature(window);
        await WaitForParameterAsync("-Name");
        Assert.Equal("Get-Process", ((CommandSignatureViewModel)card.DataContext!).CommandName);
        Assert.Contains("Stopped frame", ((CommandSignatureViewModel)card.DataContext).Origin);
        Assert.True(input.IsFocused);
        Assert.False(completion.IsOpen);

        var closeCount = 0;
        popup.Closed += (_, _) => closeCount++;
        window.KeyTextInput("h");
        Assert.Equal(prefix + "h" + suffix, input.Text);
        await WaitForParameterAsync("-Name");
        Press(window, Key.End, PhysicalKey.End);
        await WaitForParameterAsync("-Module");
        Assert.Equal(0, closeCount);
        var pane = window.FindControl<Control>("OwnedDebugImmediatePane")!;
        Assert.True(card.TranslatePoint(default, pane) is { X: >= 0 } origin && origin.X + card.Bounds.Width <= pane.Bounds.Width + 1);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-immediate-signature-640.png", shell.ContentRoot)));

        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(popup.IsOpen);
        RequestSignature(window);
        await WaitForParameterAsync("-Module");
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        Assert.False(popup.IsOpen);
        await UiTestHost.WaitForAsync(() => completion.IsOpen);
        Assert.Equal(prefix + "h" + suffix, input.Text);
        Assert.Equal(stop, debugger.StopId);
        Assert.Empty(debugger.ImmediateTranscript);
        Assert.True(input.IsFocused);

        const string method = "[Math]::Max(";
        input.Text = method;
        input.CaretIndex = method.Length;
        RequestSignature(window);
        await UiTestHost.WaitForAsync(() => popup.IsOpen &&
            card.DataContext is CommandSignatureViewModel { IsMethodSignature: true, HasMultipleSets: true });
        window.KeyTextInput("17.5, ");
        await UiTestHost.WaitForAsync(() => popup.IsOpen && card.DataContext is CommandSignatureViewModel
            { IsRefreshing: false, ActiveParameter: { Name: "val2", TypeName: "double" } });
        Assert.Equal(stop, debugger.StopId);
        var signature = (CommandSignatureViewModel)card.DataContext!;
        Assert.Contains("Stopped frame", signature.Origin);
        var prior = signature.SelectedIndex;
        Press(window, Key.PageDown, PhysicalKey.PageDown);
        Assert.NotEqual(prior, signature.SelectedIndex);
        Assert.Equal((method + "17.5, ", method.Length + "17.5, ".Length), (input.Text, input.CaretIndex));
        Assert.Empty(debugger.ImmediateTranscript);

        Task WaitForParameterAsync(string name) => UiTestHost.WaitForAsync(() => popup.IsOpen && card.Bounds.Width > 0 &&
            card.DataContext is CommandSignatureViewModel { IsRefreshing: false } signature && signature.ActiveParameterLabel == name);
    }

    [AvaloniaTheory]
    [InlineData("edit")]
    [InlineData("caret")]
    [InlineData("frame round trip")]
    [InlineData("escape")]
    public async Task OwnedImmediateSignatureDiscardsMetadataFromRetiredRequests(string change)
    {
        using var files = new ScriptFile("'script remains stopped'\n");
        var started = new TaskCompletionSource<(long Stop, int Frame, string Text, int Caret, CancellationToken Token)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<CommandSignatureHelp?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var launcher = new ControlledLauncher
        {
            ImmediateSignature = (stop, frame, text, caret, token) =>
            {
                started.TrySetResult((stop, frame, text, caret, token));
                return reply.Task;
            }
        };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        var active = new DebugCallStackFrameInfo(0, "Active", files.Path, 1, 1, "", []) { HasVerifiedLocalScope = true };
        var caller = active with { Index = 1, FunctionName = "Caller" };
        launcher.SendStop(new(files.Path, 1, 1, "Active", "Active", 0, [], [active, caller], []) { StopId = 71 });
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Press(window, Key.I, PhysicalKey.I, RawInputModifiers.Control | RawInputModifiers.Alt);
        var input = window.FindControl<TextBox>("OwnedDebugImmediateInput")!;
        var popup = window.FindControl<Popup>("OwnedDebugImmediateSignaturePopup")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        const string draft = "Get-Process -Name";
        window.KeyTextInput(draft);
        RequestSignature(window);
        var request = await started.Task.WaitAsync(token);
        Assert.Equal((71L, 0, draft, draft.Length), (request.Stop, request.Frame, request.Text, request.Caret));
        Assert.False(debugger.CanResume);
        switch (change)
        {
            case "edit": window.KeyTextInput(" x"); break;
            case "caret": Press(window, Key.Left, PhysicalKey.ArrowLeft); break;
            case "frame round trip":
                debugger.SelectedFrame = debugger.Frames.Single(frame => frame.Index == 1);
                debugger.SelectedFrame = debugger.Frames.Single(frame => frame.Index == 0);
                break;
            default: Press(window, Key.Escape, PhysicalKey.Escape); break;
        }
        await UiTestHost.WaitForAsync(() => request.Token.IsCancellationRequested);
        Press(window, Key.F10, PhysicalKey.F10);
        Assert.False(launcher.ResumeId.Task.IsCompleted);
        reply.SetResult(new("Get-Process", "Get-Process", "Management",
            [new("Name", "Get-Process -Name", true, "Name", [])], Source: CommandSignatureSource.DebuggerFrame)
        {
            InvocationStartOffset = 0,
            InvocationNameEndOffset = "Get-Process".Length
        });
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Assert.False(popup.IsOpen);
        Assert.Equal(71L, debugger.StopId);
        Assert.Equal(change == "edit" ? draft + " x" : draft, input.Text);
        Assert.Empty(debugger.ImmediateTranscript);
    }

    private static void RequestSignature(Window window) =>
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);
}
