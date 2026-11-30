using System.Threading.Channels;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class TracepointManagerUiTests
{
    private static readonly BreakpointInfo Line = new(1, "trace.ps1", 12, 0, Enabled: false);

    [AvaloniaFact]
    public async Task EditsLiteralDataWithKeyboardAndRestoresTheSameLineBreakpoint()
    {
        var sessions = new ManagerSessions(Line);
        await using var shell = await LaunchAsync(sessions);
        var manager = OpenManager(shell);
        var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
        var edit = manager.FindControl<Button>("EditTracepointButton")!;
        var condition = manager.FindControl<Button>("EditBreakpointConditionButton")!;
        var breakpoint = Assert.Single(shell.ViewModel.SelectedRunspace!.Breakpoints);
        var session = Assert.Single(sessions.Sessions);
        Assert.False(edit.IsEffectivelyEnabled);
        grid.SelectedItem = breakpoint;
        Assert.True(condition.IsEffectivelyEnabled);
        Assert.Equal("Add Tracepoint...", edit.Content);

        var (dialog, message, variables) = await OpenEditorAsync(manager, edit, useKeyboard: true);
        Assert.Same(manager, dialog.Owner);
        var remove = dialog.FindControl<Button>("RemoveTracepointButton")!;
        var error = dialog.FindControl<TextBlock>("TracepointError")!;
        Assert.Equal("runspace1 / trace.ps1:12", dialog.FindControl<TextBlock>("TracepointLocation")!.Text);
        Assert.Equal("Message (optional)", Peer(message).GetLabeledBy()?.GetName());
        Assert.Equal("Variable names (optional)", Peer(variables).GetLabeledBy()?.GetName());
        Assert.False(remove.IsVisible);

        const string literal = "item=$item; {nothing expands}";
        dialog.KeyTextInput(literal);
        Press(dialog, Key.Tab, PhysicalKey.Tab);
        Assert.True(variables.IsFocused);
        dialog.KeyTextInput("item, , count");
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => error.IsVisible && variables.IsFocused);
        Assert.True(dialog.IsVisible);
        Assert.Equal(AutomationLiveSetting.Assertive, Peer(error).GetLiveSetting());
        Assert.Contains("between commas", Peer(error).GetName(), StringComparison.Ordinal);
        Assert.Empty(session.Requests);

        session.NextError = new ArgumentException("Use a variable name, not a property access.");
        variables.SelectAll();
        dialog.KeyTextInput("item.Length");
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => error.Text == "Use a variable name, not a property access." && variables.IsFocused);
        Assert.True(dialog.IsVisible);
        Assert.Equal(literal, message.Text);
        Assert.Equal("item.Length", variables.Text);
        Assert.Null(breakpoint.Tracepoint);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "tracepoint-editor-validation.png", shell.ContentRoot)));

        variables.SelectAll();
        dialog.KeyTextInput(" item, count ");
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && edit.IsFocused);
        var tracepoint = Assert.IsType<TracepointInfo>(breakpoint.Tracepoint);
        Assert.Equal(literal, tracepoint.Message);
        Assert.Equal(["item", "count"], tracepoint.Variables);
        Assert.False(condition.IsEffectivelyEnabled);
        Assert.Equal("Edit Tracepoint...", edit.Content);
        Assert.Same(breakpoint, grid.SelectedItem);
        Assert.Equal("Disabled", breakpoint.State);
        await UiTestHost.WaitForAsync(() => HasGridText("Tracepoint") && HasGridText("Log without pausing") && HasGridText("Disabled"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "tracepoint-breakpoints-manager.png", shell.ContentRoot)));

        Invoke(manager.FindControl<Button>("ToggleBreakpointEnabledButton")!);
        await UiTestHost.WaitForAsync(() => breakpoint.State == "Enabled" && HasGridText("Enabled"));
        Assert.Same(tracepoint, breakpoint.Tracepoint);

        (dialog, message, variables) = await OpenEditorAsync(manager, edit, useKeyboard: true);
        Assert.Equal(literal, message.SelectedText);
        Assert.Equal("item, count", variables.Text);
        dialog.KeyTextInput("discard this edit");
        Press(dialog, Key.Escape, PhysicalKey.Escape);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && edit.IsFocused);
        Assert.Same(tracepoint, breakpoint.Tracepoint);
        Assert.Equal(2, session.Requests.Count);

        (dialog, message, variables) = await OpenEditorAsync(manager, edit);
        dialog.KeyTextInput("updated literal message");
        Press(dialog, Key.Tab, PhysicalKey.Tab);
        Assert.True(variables.IsFocused);
        variables.SelectAll();
        Press(dialog, Key.Back, PhysicalKey.Backspace);
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && edit.IsFocused);
        var updated = Assert.IsType<TracepointInfo>(breakpoint.Tracepoint);
        Assert.Equal("updated literal message", updated.Message);
        Assert.Empty(updated.Variables);
        Assert.Same(breakpoint, grid.SelectedItem);

        (dialog, _, _) = await OpenEditorAsync(manager, edit);
        remove = dialog.FindControl<Button>("RemoveTracepointButton")!;
        Assert.True(remove.IsVisible);
        Assert.Contains("standard breakpoint", Peer(remove).GetHelpText(), StringComparison.Ordinal);
        Invoke(remove);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible && edit.IsFocused);
        Assert.Equal((Line.Id, null), session.Requests[^1]);
        Assert.Null(breakpoint.Tracepoint);
        Assert.Equal((BreakpointKind.Line, "Line", "Enabled"), (breakpoint.Kind, breakpoint.KindLabel, breakpoint.State));
        Assert.True(condition.IsEffectivelyEnabled);
        Assert.Same(breakpoint, grid.SelectedItem);

        bool HasGridText(string text) => grid.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => block.IsEffectivelyVisible && block.Text == text);
    }

    [AvaloniaFact]
    public async Task ExplainsWhyConditionsCustomActionsAndNamedBreakpointsCannotBeConverted()
    {
        var sessions = new ManagerSessions(
            Line with { Condition = "$item -eq 3" },
            Line with { Id = 2, Line = 13, HasCustomAction = true },
            Line with { Id = 3, Kind = BreakpointKind.Command, Target = "Get-Item" },
            Line with { Id = 4, Kind = BreakpointKind.Variable, Target = "item" });
        await using var shell = await LaunchAsync(sessions);
        var manager = OpenManager(shell);
        var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
        var edit = manager.FindControl<Button>("EditTracepointButton")!;
        var help = manager.FindControl<TextBlock>("TracepointActionHelp")!;

        VerifyBlocked(1, "Conditions are not overwritten", "$item -eq 3");
        VerifyBlocked(2, "custom PowerShell action is not overwritten", "Custom action");
        VerifyBlocked(3, "only available on line breakpoints", string.Empty);
        VerifyBlocked(4, "only available on line breakpoints", string.Empty);
        Assert.Empty(Assert.Single(sessions.Sessions).Requests);

        void VerifyBlocked(int id, string reason, string action)
        {
            var row = shell.ViewModel.SelectedRunspace!.Breakpoints.Single(item => item.Id == id);
            grid.SelectedItem = row;
            Assert.False(edit.IsEffectivelyEnabled);
            Assert.True(help.IsEffectivelyVisible);
            Assert.Contains(reason, help.Text, StringComparison.Ordinal);
            Assert.Equal(help.Text, Peer(edit).GetHelpText());
            Assert.Equal(action, row.ActionLabel);
            Assert.Null(row.Tracepoint);
        }
    }

    [AvaloniaFact]
    public async Task EmptyConfigurationIsValidAndSavesToTheDialogOwnerEvenWhenRunspaceSelectionChanges()
    {
        var sessions = new ManagerSessions(Line);
        await using var shell = await LaunchAsync(sessions);
        var owner = shell.ViewModel.SelectedRunspace!;
        var breakpoint = Assert.Single(owner.Breakpoints);
        var manager = OpenManager(shell);
        manager.FindControl<DataGrid>("BreakpointGrid")!.SelectedItem = breakpoint;
        var (dialog, _, _) = await OpenEditorAsync(manager, manager.FindControl<Button>("EditTracepointButton")!);
        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        Assert.NotSame(owner, shell.ViewModel.SelectedRunspace);

        Press(dialog, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        var tracepoint = Assert.IsType<TracepointInfo>(breakpoint.Tracepoint);
        Assert.Equal(string.Empty, tracepoint.Message);
        Assert.Empty(tracepoint.Variables);
        Assert.Equal((Line.Id, tracepoint), Assert.Single(sessions.Sessions[0].Requests));
        Assert.Empty(sessions.Sessions[1].Requests);
        Assert.Empty(shell.ViewModel.SelectedRunspace!.Breakpoints);
    }

    private static Task<UiShellHandle> LaunchAsync(ManagerSessions sessions) =>
        UiTestHost.LaunchMainWindowAsync(configureServices: services => services.AddSingleton<IPowerShellSessionManager>(sessions));

    private static BreakpointsWindow OpenManager(UiShellHandle shell)
    {
        shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
    }

    private static async Task<(TracepointWindow Dialog, TextBox Message, TextBox Variables)> OpenEditorAsync(
        BreakpointsWindow manager, Button edit, bool useKeyboard = false)
    {
        if (useKeyboard)
        {
            Assert.True(edit.Focus());
            Press(manager, Key.Space, PhysicalKey.Space);
            manager.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        }
        else
        {
            Invoke(edit);
        }
        await UiTestHost.WaitForAsync(() => manager.OwnedWindows.OfType<TracepointWindow>().Any());
        var dialog = Assert.Single(manager.OwnedWindows.OfType<TracepointWindow>());
        var message = dialog.FindControl<TextBox>("TracepointMessageInput")!;
        await UiTestHost.WaitForAsync(() => message.IsFocused);
        return (dialog, message, dialog.FindControl<TextBox>("TracepointVariablesInput")!);
    }

    private static AutomationPeer Peer(Control control) => ControlAutomationPeer.CreatePeerForElement(control)!;

    private static void Invoke(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled);
        Assert.IsAssignableFrom<IInvokeProvider>(Peer(button)).Invoke();
    }

    private static void Press(TopLevel target, Key key, PhysicalKey physicalKey) =>
        target.KeyPress(key, RawInputModifiers.None, physicalKey, null);

    private sealed class ManagerSessions(params BreakpointInfo[] initialBreakpoints) : IPowerShellSessionManager
    {
        public List<ManagerSession> Sessions { get; } = [];

        public Task<IPowerShellSession> CreateSessionAsync(string name, CancellationToken cancellationToken = default)
        {
            var session = new ManagerSession(name, Sessions.Count == 0 ? initialBreakpoints : []);
            Sessions.Add(session);
            return Task.FromResult<IPowerShellSession>(session);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ManagerSession(string name, IEnumerable<BreakpointInfo> breakpoints) : IPowerShellSession
    {
        private readonly Dictionary<int, BreakpointInfo> _breakpoints = breakpoints.ToDictionary(item => item.Id);

        public string Name { get; } = name;
        public List<(int Id, TracepointInfo? Tracepoint)> Requests { get; } = [];
        public ArgumentException? NextError { get; set; }

        private sealed record EditContext(ManagerSession Owner) : BreakpointEditContext;

        public BreakpointEditContext? CaptureBreakpointEditContext(long? expectedStopId) =>
            expectedStopId is null ? new EditContext(this) : null;

        public Task<bool> TrySetLineBreakpointTracepointAsync(int breakpointId, TracepointInfo? tracepoint,
            BreakpointEditContext context, CancellationToken cancellationToken = default)
        {
            if (context is not EditContext edit || !ReferenceEquals(edit.Owner, this))
            {
                return Task.FromResult(false);
            }
            Requests.Add((breakpointId, tracepoint));
            if (NextError is { } error)
            {
                NextError = null;
                return Task.FromException<bool>(error);
            }
            _breakpoints[breakpointId] = _breakpoints[breakpointId] with { Tracepoint = tracepoint };
            return Task.FromResult(true);
        }

        public Task<bool> SetBreakpointEnabledAsync(int breakpointId, bool enabled, CancellationToken cancellationToken = default)
        {
            _breakpoints[breakpointId] = _breakpoints[breakpointId] with { Enabled = enabled };
            return Task.FromResult(true);
        }

        public Task<bool> TrySetBreakpointEnabledAsync(int breakpointId, bool enabled, BreakpointEditContext context,
            CancellationToken cancellationToken = default) => context is EditContext edit && ReferenceEquals(edit.Owner, this)
            ? SetBreakpointEnabledAsync(breakpointId, enabled, cancellationToken)
            : Task.FromResult(false);

        public IReadOnlyList<BreakpointInfo> GetBreakpointSnapshot() => _breakpoints.Values.ToArray();
        public Task<IReadOnlyList<ProviderEntry>> GetDrivesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ProviderEntry>>([]);
        public Task<string> GetPromptTextAsync(CancellationToken cancellationToken = default) => Task.FromResult("PS> ");
        public Task<IReadOnlyList<ParseIssue>> ParseAsync(string scriptText, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ParseIssue>>([]);
        public Task<IReadOnlyList<CompletionItem>> CompleteAsync(string scriptText, int cursorIndex, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<CompletionItem>>([]);
        public Task<AliasExpansion?> GetAliasExpansionAsync(string scriptText, int caretOffset, CancellationToken cancellationToken = default) => Task.FromResult<AliasExpansion?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<ChannelReader<SessionEvent>> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task StopAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CompletionItem>> CompletePausedDebuggerAsync(DebugStopInfo stop, string scriptText, int cursorIndex, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<HelpContent> GetHelpAsync(string commandName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ProviderEntry>> GetChildrenAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BreakpointInfo?> ToggleLineBreakpointAsync(string sourcePath, int line, int column = 0, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BreakpointInfo> AddLineBreakpointAsync(string sourcePath, int line, CancellationToken cancellationToken = default, bool deferBinding = false) => throw new NotSupportedException();
        public Task<bool> SetLineBreakpointConditionAsync(int breakpointId, string? condition, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> RemoveBreakpointAsync(int breakpointId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ResumeDebuggerAsync(DebugResumeActionKind action, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ExecutionSummary> ExecuteDebuggerCommandAsync(string commandText, int frameIndex = 0, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DebuggerWatchResult> EvaluatePausedWatchAsync(string expression, int frameIndex, DebuggerWatchEvaluationMode mode, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ExecutionSummary> ExecuteWatchExpressionAsync(string expression, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ObjectInspectionSnapshot?> InspectObjectAsync(object target, bool previewOnly, DebugStopInfo? debuggerStop, int debuggerFrame, CancellationToken cancellationToken = default, bool evaluateDeferred = false) => throw new NotSupportedException();
        public Task SetInspectablePropertyAsync(object target, string propertyName, object? value, CancellationToken cancellationToken = default, DebugStopInfo? debuggerStop = null, int debuggerFrame = 0) => throw new NotSupportedException();
    }
}
