using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyNativeQuickHistoryAsync(MainWindow window, RunspaceTabViewModel runspace,
        Func<string, int, Task> submit, string backend, Func<Window, Task> waitForInput,
        Func<Window, Key, KeyModifiers, Task> send, Func<Window, string, Task> type, Func<Window, Task> holdEnter)
    {
        Stage("Recall a command with repeated native Enter without submitting it");
        const string search = "native relay history";
        const string older = "'native relay history ridge'";
        const string newer = "'native relay history harbor'";
        const string draft = "Select-Object -First 2";
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        await submit(older, 1);
        await submit(newer, 1);
        var execution = runspace.LatestExecutionRequestId;
        var liveOutput = runspace.ResultRows.Single();
        var input = FindById<TextBox>(window, "PsaConsoleInput");
        runspace.CommandText = draft;
        await WaitUntilAsync(() => input.Text == draft);
        input.CaretIndex = 8;
        Require(input.Focus(), "Could not focus the live command draft.");
        await waitForInput(window);
        await send(window, Key.R, KeyModifiers.Control);
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is TextBox { Name: "QuickHistoryQuery" } &&
            window.GetVisualDescendants().OfType<TextBlock>().Any(control => control is { Name: "QuickHistoryPreview", IsEffectivelyVisible: true }));
        var query = FindByName<TextBox>(window, "QuickHistoryQuery");
        var preview = FindByName<TextBlock>(window, "QuickHistoryPreview");
        await type(window, search);
        await WaitUntilAsync(() => query.Text == search && preview.Text == newer);
        await send(window, Key.R, KeyModifiers.Control);
        await WaitUntilAsync(() => preview.Text == older);
        await CaptureAsync(window, $"{backend}-native-quick-history.png");
        var downs = 0;
        var ups = 0;
        window.AddHandler(InputElement.KeyDownEvent, CountDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.KeyUpEvent, CountUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        try
        {
            await holdEnter(window);
            await WaitUntilAsync(() => ups > 0 && input.IsFocused && input.Text == older && !query.IsEffectivelyVisible);
            Require(downs > 1 && ups == 1, $"Expected repeated Enter downs followed by one release, got {downs} downs and {ups} ups.");
        }
        finally
        {
            window.RemoveHandler(InputElement.KeyDownEvent, CountDown);
            window.RemoveHandler(InputElement.KeyUpEvent, CountUp);
        }
        Require(runspace.LatestExecutionRequestId == execution && ReferenceEquals(runspace.ResultRows.Single(), liveOutput),
            "Holding Enter ran the recalled command.");
        await send(window, Key.Down, KeyModifiers.None);
        await WaitUntilAsync(() => input.Text == newer);
        await send(window, Key.Down, KeyModifiers.None);
        await WaitUntilAsync(() => input.Text == draft && input.CaretIndex == 8);
        await send(window, Key.R, KeyModifiers.Control);
        await WaitUntilAsync(() => query.IsFocused);
        await send(window, Key.Escape, KeyModifiers.None);
        await WaitUntilAsync(() => input.IsFocused && !query.IsEffectivelyVisible);
        Require(input.Text == draft && input.CaretIndex == 8 && runspace.LatestExecutionRequestId == execution,
            "Canceling history changed or submitted the draft.");
        _report["NativeQuickHistory"] = new { Recalled = older, EnterDowns = downs, EnterUps = ups, HeldEnterDidNotSubmit = true, DraftAndCaretRestored = true };

        void CountDown(object? sender, KeyEventArgs args) { if (args.Key == Key.Enter) downs++; }
        void CountUp(object? sender, KeyEventArgs args) { if (args.Key == Key.Enter) ups++; }
    }
}
