using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointActionAdmissionUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetiredModalKeepsItsDraftButOnlyAReopenedEditorCanApply(bool tracepoint)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-breakpoint-action-modal-");
        try
        {
            var path = Path.Combine(directory.FullName, "modal.ps1");
            await File.WriteAllTextAsync(path, "$reading = 41\n$reading += 1\n$reading", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var vm = shell.ViewModel;
            var owner = vm.SelectedRunspace!;
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;
            document.CaretLine = 1;
            await vm.ToggleBreakpointCommand.ExecuteAsync(null);
            var breakpoint = Assert.Single(owner.Breakpoints);
            Task? debug = null;
            if (!tracepoint)
            {
                debug = vm.DebugDocumentCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => owner.IsDebuggerStopped && document.CurrentExecutionLine == 1);
            }

            shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
            manager.FindControl<DataGrid>("BreakpointGrid")!.SelectedItem = breakpoint;
            var edit = manager.FindControl<Button>(tracepoint ? "EditTracepointButton" : "EditBreakpointConditionButton")!;
            var (dialog, input, error) = await OpenEditorAsync();
            var draft = tracepoint ? "reading changed" : "$true";
            dialog.KeyTextInput(draft);
            if (tracepoint)
            {
                owner.CommandText = "'a separate invocation completed'";
                await vm.RunCommandCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.ResultRows.Contains("a separate invocation completed"));
            }
            else
            {
                var firstStopId = owner.CurrentDebuggerStop!.StopId;
                await vm.StepOverCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => owner.IsDebuggerStopped && owner.CurrentDebuggerStop!.StopId > firstStopId);
                Assert.Equal(2, owner.CurrentDebuggerStop!.Line);
            }

            Press(dialog, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => error.IsVisible && error.Text == MainWindowViewModel.BreakpointEditorContextChanged);
            Assert.True(dialog.IsVisible);
            Assert.Equal(draft, input.Text);
            var unchanged = Assert.Single(owner.Session.GetBreakpointSnapshot());
            Assert.Null(unchanged.Condition);
            Assert.Null(unchanged.Tracepoint);

            Press(dialog, Key.Escape, PhysicalKey.Escape);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && edit.IsEffectivelyEnabled);
            (dialog, _, _) = await OpenEditorAsync();
            dialog.KeyTextInput(draft);
            Press(dialog, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
            Assert.Equal(draft, tracepoint ? breakpoint.Tracepoint?.Message : breakpoint.Condition);
            Assert.Same(breakpoint, Assert.Single(owner.Breakpoints));
            manager.Close();

            if (debug is not null)
            {
                await vm.ContinueDebugCommand.ExecuteAsync(null);
                await debug.WaitAsync(token);
                await UiTestHost.WaitForAsync(() => !owner.IsBusy);
            }

            async Task<(Window Dialog, TextBox Input, TextBlock Error)> OpenEditorAsync()
            {
                Assert.True(edit.IsEffectivelyEnabled);
                Assert.IsAssignableFrom<IInvokeProvider>(ControlAutomationPeer.CreatePeerForElement(edit)).Invoke();
                await UiTestHost.WaitForAsync(() => manager.OwnedWindows.Any(window => window.IsVisible));
                var modal = Assert.Single(manager.OwnedWindows, window => window.IsVisible);
                var draftBox = modal.FindControl<TextBox>(tracepoint ? "TracepointMessageInput" : "ConditionInput")!;
                var feedback = modal.FindControl<TextBlock>(tracepoint ? "TracepointError" : "ConditionError")!;
                await UiTestHost.WaitForAsync(() => draftBox.IsFocused);
                return (modal, draftBox, feedback);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Press(TopLevel target, Key key, PhysicalKey physicalKey) =>
        target.KeyPress(key, RawInputModifiers.None, physicalKey, null);
}
