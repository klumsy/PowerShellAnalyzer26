using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class LiveCommandSignatureHelpUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LiveSignatureTracksEditsAndCaretThenHandsOffToCompletion(bool paused)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        var token = TestContext.Current.CancellationToken;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        runspace.CommandText = "Import-Module Microsoft.PowerShell.Management -ErrorAction Stop";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);

        long? stopId = null;
        if (paused)
        {
            var path = PausedSignatureHelpIntegrationTests.ScriptPath;
            var line = PausedSignatureHelpIntegrationTests.StopLine;
            await vm.OpenDocumentFromPathAsync(path, token);
            Assert.NotNull(await runspace.Session.ToggleLineBreakpointAsync(path, line, cancellationToken: token));
            Press(Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.SelectedCallStackFrame?.Index == 0);
            var stop = Assert.IsType<DebugStopInfo>(runspace.CurrentDebuggerStop);
            Assert.True(stop.StopId > 0);
            Assert.Equal(line, stop.Line);
            stopId = stop.StopId;
        }

        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var commandBox = workspace.FindControl<TextBox>("CommandBox")!;
        var signature = workspace.FindControl<Popup>("CommandSignaturePopup")!;
        var completion = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        var card = workspace.FindControl<CommandSignatureCard>("ReplSignatureCard")!;
        var activeParameter = card.FindControl<TextBlock>("SignatureActiveParameter")!;
        var transcript = runspace.TranscriptBlocks.ToArray();

        const string shortValue = "Get-Process -Name 'pws";
        const string longValue = shortValue + "h";
        const string tail = "' -Mod";
        var initial = paused ? shortValue : longValue;
        var edited = paused ? longValue : shortValue;
        Assert.True(commandBox.Focus());
        window.KeyTextInput(initial + tail);
        commandBox.CaretIndex = initial.Length;
        AssertDraft(initial + tail, initial.Length);
        Assert.False(signature.IsOpen);

        RequestSignature();
        await WaitForParameterAsync("-Name");
        Assert.Equal("Get-Process", card.FindControl<TextBlock>("SignatureCommandName")!.Text);
        if (paused)
        {
            Assert.StartsWith("Stopped frame", card.FindControl<TextBlock>("SignatureOrigin")!.Text);
        }
        Assert.False(completion.IsOpen);
        AssertDraft(initial + tail, initial.Length);

        var closeCount = 0;
        signature.Closed += (_, _) => closeCount++;
        if (paused)
        {
            window.KeyTextInput("h");
        }
        else
        {
            Press(Key.Back, PhysicalKey.Backspace);
        }
        var draft = edited + tail;
        AssertDraft(draft, edited.Length);
        Assert.True(signature.IsOpen, "Editing a parameter value should keep signature help open.");
        await WaitForParameterAsync("-Name");
        Assert.False(completion.IsOpen);

        Press(Key.End, PhysicalKey.End);
        AssertDraft(draft, draft.Length);
        Assert.True(signature.IsOpen, "Moving within the invocation should keep signature help open.");
        await WaitForParameterAsync("-Module");
        Assert.Equal(0, closeCount);
        Assert.False(completion.IsOpen);
        var capture = paused ? "live-debug-console-signature.png" : "live-repl-signature.png";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, capture, shell.ContentRoot)));

        Press(Key.Escape, PhysicalKey.Escape);
        Assert.False(signature.IsOpen);
        Assert.False(completion.IsOpen);
        AssertDraft(draft, draft.Length);

        RequestSignature();
        await WaitForParameterAsync("-Module");
        Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        Assert.False(signature.IsOpen);
        await UiTestHost.WaitForAsync(() => completion.IsOpen);
        Assert.Contains(runspace.CommandSuggestions, suggestion => suggestion.CompletionText == "-Module");
        Assert.False(signature.IsOpen);
        AssertDraft(draft, draft.Length);

        var twoInvocations = draft + "; " + draft;
        commandBox.Text = twoInvocations;
        commandBox.CaretIndex = draft.Length;
        RequestSignature();
        await WaitForParameterAsync("-Module");
        Press(Key.End, PhysicalKey.End);
        await UiTestHost.WaitForAsync(() => !signature.IsOpen && card.DataContext is null);
        AssertDraft(twoInvocations, twoInvocations.Length);

        runspace.AddCommandToHistory(twoInvocations);
        RequestSignature();
        await WaitForParameterAsync("-Module");
        Press(Key.Up, PhysicalKey.ArrowUp);
        Assert.False(signature.IsOpen);
        Assert.False(completion.IsOpen);
        AssertDraft(twoInvocations, twoInvocations.Length);

        void AssertDraft(string expected, int caret)
        {
            Assert.True(commandBox.IsFocused);
            Assert.Equal(expected, commandBox.Text);
            Assert.Equal(expected, runspace.CommandText);
            Assert.Equal(caret, commandBox.CaretIndex);
            Assert.Equal(paused, runspace.IsDebuggerStopped);
            Assert.Equal(stopId, runspace.CurrentDebuggerStop?.StopId);
            Assert.Equal(transcript, runspace.TranscriptBlocks);
        }

        Task WaitForParameterAsync(string expected) => UiTestHost.WaitForAsync(() =>
            signature.IsOpen && activeParameter.IsEffectivelyVisible && activeParameter.Bounds.Height > 0 &&
            activeParameter.Text == expected);

        void RequestSignature() =>
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control | RawInputModifiers.Shift);

        void Press(Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
            window.KeyPress(key, modifiers, physicalKey, null);
    }
}
