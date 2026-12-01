using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class OwnedScriptDebuggerUiTests
{
    [AvaloniaFact]
    public async Task ImmediateSplatVariableCompletionKeepsTheCallerScopeAndDoesNotRunTheDraft()
    {
        using var files = new ScriptFile("""
            function Invoke-PsaLeaf {
                $aaActiveOptions = @{ Path = 'active.txt' }
                'leaf output'
            }
            function Invoke-PsaCaller {
                $aaCallerOptions = @{ Path = 'caller.txt' }
                Invoke-PsaLeaf
            }
            Invoke-PsaCaller
            """);
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, TestContext.Current.CancellationToken);
        await ToggleLineAsync(shell.ViewModel, 3);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        debugger.Launch();
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Press(window, Key.F5, PhysicalKey.F5);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry);
        var stop = debugger.StopId;
        var location = debugger.Location;
        var caller = Assert.Single(debugger.Frames, frame => frame.Name == "Invoke-PsaCaller");
        Assert.True(caller.HasVerifiedLocalScope);
        debugger.SelectedFrame = caller;
        Press(window, Key.I, PhysicalKey.I, RawInputModifiers.Control | RawInputModifiers.Alt);
        var input = window.FindControl<TextBox>("OwnedDebugImmediateInput")!;
        var popup = window.FindControl<Popup>("OwnedDebugImmediateSuggestions")!;
        var list = window.FindControl<ListBox>("OwnedDebugImmediateSuggestionList")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        const string prefix = "Get-Item @";
        const string suffix = " # keep the draft";
        const string name = "@aaCallerOptions";
        window.KeyTextInput(prefix + suffix);
        input.CaretIndex = prefix.Length;
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && debugger.ImmediateSuggestions.Any(row => row.CompletionText == name));
        Assert.DoesNotContain(debugger.ImmediateSuggestions, row => row.CompletionText == "@aaActiveOptions");
        var target = debugger.ImmediateSuggestions.Select(row => row.CompletionText).ToList().IndexOf(name);
        for (var i = list.SelectedIndex; i < target; ++i)
        {
            Press(window, Key.Down, PhysicalKey.ArrowDown);
        }
        Assert.Equal(name, Assert.IsType<CompletionSuggestionViewModel>(list.SelectedItem).CompletionText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-caller-splat-completion-640.png", shell.ContentRoot)));
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(prefix[..^1] + name + suffix, input.Text);
        Assert.Equal(prefix.Length - 1 + name.Length, input.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.Equal(stop, debugger.StopId);
        Assert.Equal(location, debugger.Location);
        Assert.Same(caller, debugger.SelectedFrame);
        Assert.Empty(debugger.ImmediateTranscript);
    }

    [AvaloniaFact]
    public async Task ImmediateCompletionAcceptsExactNativeSpanAtMinimumSizeWithoutRunningDraft()
    {
        using var files = new ScriptFile("$reading = 21\n'after pause'\n");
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
        var stop = debugger.StopId;

        Press(window, Key.I, PhysicalKey.I, RawInputModifiers.Control | RawInputModifiers.Alt);
        var input = window.FindControl<TextBox>("OwnedDebugImmediateInput")!;
        var popup = window.FindControl<Popup>("OwnedDebugImmediateSuggestions")!;
        var list = window.FindControl<ListBox>("OwnedDebugImmediateSuggestionList")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        const string prefix = "$reading.ToStr";
        const string suffix = " # do not run";
        window.KeyTextInput(prefix + suffix);
        input.CaretIndex = prefix.Length;
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => popup.IsOpen && list.SelectedItem is CompletionSuggestionViewModel { CompletionText: "ToString(" });
        await UiTestHost.WaitForAsync(() => list.GetVisualDescendants().OfType<ListBoxItem>().Any(row =>
            row.DataContext is CompletionSuggestionViewModel { CompletionText: "ToString(" } && row.Bounds.Height > 0));
        var pane = window.FindControl<Control>("OwnedDebugImmediatePane")!;
        Assert.NotNull(popup.Child);
        var menu = popup.Child!;
        Assert.True(menu.TranslatePoint(default, pane) is { X: >= 0 } menuOrigin &&
            menuOrigin.X + menu.Bounds.Width <= pane.Bounds.Width + 1);
        Assert.True(input.IsFocused);
        Assert.Empty(debugger.ImmediateTranscript);
        Assert.Equal(stop, debugger.StopId);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-immediate-completion-640.png", shell.ContentRoot)));
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal("$reading.ToString(" + suffix, input.Text);
        Assert.Equal("$reading.ToString(".Length, input.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.True(input.IsFocused);
        Assert.Empty(debugger.ImmediateTranscript);
        Assert.Equal(stop, debugger.StopId);
    }

    [AvaloniaTheory]
    [InlineData("edit")]
    [InlineData("caret")]
    [InlineData("frame")]
    [InlineData("escape")]
    [InlineData("stop")]
    public async Task ImmediateCompletionDiscardsRepliesForRetiredContext(string change)
    {
        using var files = new ScriptFile("'target'\n");
        var offered = new TaskCompletionSource<IReadOnlyList<CompletionItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<(long, int, string, int, CancellationToken)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var launcher = new ControlledLauncher
        {
            CompleteImmediate = (stop, frame, text, caret, token) =>
            {
                started.TrySetResult((stop, frame, text, caret, token));
                return offered.Task;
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
        var stop = new DebugStopInfo(files.Path, 1, 1, "Active", "Active", 0, [], [active, caller], []) { StopId = 47 };
        launcher.SendStop(stop);
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Press(window, Key.I, PhysicalKey.I, RawInputModifiers.Control | RawInputModifiers.Alt);
        var input = window.FindControl<TextBox>("OwnedDebugImmediateInput")!;
        var popup = window.FindControl<Popup>("OwnedDebugImmediateSuggestions")!;
        await UiTestHost.WaitForAsync(() => input.IsFocused);
        window.KeyTextInput("Get-Pro");
        Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
        var request = await started.Task.WaitAsync(token);
        Assert.Equal((47L, 0, "Get-Pro", 7), (request.Item1, request.Item2, request.Item3, request.Item4));
        Assert.False(debugger.CanResume);
        switch (change)
        {
            case "edit": window.KeyTextInput("be"); break;
            case "caret": Press(window, Key.Left, PhysicalKey.ArrowLeft); break;
            case "frame": debugger.SelectedFrame = debugger.Frames.Single(frame => frame.Index == 1); break;
            case "escape": Press(window, Key.Escape, PhysicalKey.Escape); break;
            default: launcher.SendStop(stop with { StopId = 48 }); break;
        }
        await UiTestHost.WaitForAsync(() => request.Item5.IsCancellationRequested);
        offered.SetResult([new("Get-Process", "Get-Process", "Get a process", 0, 7, CompletionKind.Command)]);
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        Assert.False(popup.IsOpen);
        Assert.Empty(debugger.ImmediateSuggestions);
        Assert.Equal(change == "edit" ? "Get-Probe" : "Get-Pro", input.Text);
        Assert.Empty(debugger.ImmediateTranscript);
    }
}
