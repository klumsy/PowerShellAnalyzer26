using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RegionHotkeyUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ctrl1UsesOnlyTheRealCompleteRegion(bool outlineIsCurrent)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var document = Assert.Single(vm.Documents);
        var runspace = Assert.Single(vm.Runspaces);
        vm.AutoParse = false;
        shell.Window.Height = 860;
        document.Text = """
            $manifest = @'
            #region @1 inside-literal
            'wrong-literal'
            #endregion
            '@
            #region @10 not-a-hotkey
            'wrong-number'
            #endregion
            #region @1 Station scan
            'ridge'
            #region Ordinary nested region
            'harbor'
            #endregion
            'summit'
            #endregion
            'wrong-outside'
            """;

        if (outlineIsCurrent)
        {
            await vm.ParseDocumentCommand.ExecuteAsync(null);
            Assert.Equal("Parse succeeded.", document.ParseSummary);
        }
        UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window).FocusEditor();
        shell.Window.KeyPress(Key.D1, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Digit1, null);
        Assert.Null(vm.RunRegion1Command.ExecutionTask);
        shell.Window.KeyPress(Key.D1, RawInputModifiers.Control, PhysicalKey.Digit1, null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count > 0);
        Assert.Equal(new[] { "ridge", "harbor", "summit" }, runspace.ResultRows.Select(row => row?.ToString()));
        if (outlineIsCurrent)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "region-hotkey-tokenized.png", shell.ContentRoot)));
        }
    }

    [AvaloniaTheory]
    [InlineData("runspace")]
    [InlineData("draft")]
    [InlineData("newer region")]
    public async Task ADelayedRegionCannotRunAfterItsSelectionIntentIsRetired(string change)
    {
        var resolver = new ControlledRegionResolver();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(
            configureServices: services => services.AddSingleton<IRegionExecutionService>(resolver));
        var vm = shell.ViewModel;
        var document = Assert.Single(vm.Documents);
        var first = Assert.Single(vm.Runspaces);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.Single(vm.Runspaces, tab => !ReferenceEquals(tab, first));
        vm.SelectedRunspace = first;
        vm.AutoParse = false;
        const string source = "#region @1\n'older-result'\n#endregion\n#region @2\n'newer-result'\n#endregion";
        document.Text = source;
        var previous = vm.RunRegion1Command.ExecuteAsync(null);
        try
        {
            await resolver.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            switch (change)
            {
                case "runspace":
                    vm.SelectedRunspace = second;
                    vm.SelectedRunspace = first;
                    break;
                case "draft":
                    document.Text += "\n# temporary change";
                    document.Text = source;
                    break;
                default:
                    await vm.RunRegion2Command.ExecuteAsync(null);
                    await UiTestHost.WaitForAsync(() => !first.IsBusy && first.ResultRows.Count == 1);
                    break;
            }
        }
        finally
        {
            resolver.Release.TrySetResult();
            await previous;
        }

        Assert.Empty(second.ResultRows);
        if (change == "newer region")
        {
            Assert.Equal("newer-result", Assert.Single(first.ResultRows)?.ToString());
        }
        else
        {
            Assert.Empty(first.ResultRows);
        }
        Assert.DoesNotContain(first.TranscriptBlocks, block => block.CommandText.Contains("older-result", StringComparison.Ordinal));
    }

    private sealed class ControlledRegionResolver : IRegionExecutionService
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<RegionResolution> ResolveAsync(string scriptText, int hotkeyNumber,
            IReadOnlyList<ScriptFold>? currentFolds, CancellationToken cancellationToken)
        {
            if (hotkeyNumber == 1)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return await new RegionExecutionService().ResolveAsync(scriptText, hotkeyNumber, currentFolds, cancellationToken);
        }
    }
}
