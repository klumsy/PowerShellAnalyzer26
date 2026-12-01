using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class PrivateBreakpointVerificationUiTests
{
    private const string Source = "$reading = 'Relay 07'\n'capture'\n'conditional stop'\n'done'\n";

    [AvaloniaFact]
    public async Task MenuVerifiesLegacyTraceAndConditionWithoutChangingTheirNativeSettings()
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.Profile, persistBreakpoints: true);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(fixture.Script, TestContext.Current.CancellationToken);
        var document = vm.SelectedDocument!;
        document.CaretLine = 4;
        var trace = Assert.Single(runspace.Breakpoints, row => row.IsTracepoint);
        var condition = Assert.Single(runspace.Breakpoints, row => row.Condition is not null);
        Assert.All(runspace.SourceBreakpointAnchors.Values, tracked => Assert.Null(tracked.Witness));
        var before = runspace.Session.GetBreakpointSnapshot().OrderBy(point => point.Id).ToArray();

        OpenMenu(shell.Window, "BreakpointsMenuItem");
        var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
        manager.Width = manager.MinWidth;
        var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
        var more = manager.FindControl<Button>("BreakpointMoreActions")!;
        var menu = Assert.IsType<MenuFlyout>(more.Flyout);
        var verify = Assert.Single(menu.Items.OfType<MenuItem>());
        foreach (var row in new[] { trace, condition })
        {
            grid.SelectedItem = row;
            Assert.True(grid.Focus());
            manager.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            manager.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            await UiTestHost.WaitForAsync(() => menu.IsOpen && verify.Bounds.Width > 0 && TopLevel.GetTopLevel(verify) is not null);
            Assert.Equal("Verify for Private Debugging", verify.Header);
            var origin = more.TranslatePoint(default, manager)!.Value;
            Assert.InRange(origin.X + more.Bounds.Width, 1, manager.ClientSize.Width);
            if (ReferenceEquals(row, trace))
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "breakpoint-private-verification-menu.png", shell.ContentRoot)));
            }
            Click(TopLevel.GetTopLevel(verify)!, verify);
            await UiTestHost.WaitForAsync(() => runspace.SourceBreakpointAnchors[row.Id].Witness is not null);
            Assert.Same(row, grid.SelectedItem);
            Assert.Contains($"Verified {row.FileName}:{row.Line}", runspace.StatusText);
        }
        Assert.Equal(4, document.CaretLine);
        Assert.Equal(before, runspace.Session.GetBreakpointSnapshot().OrderBy(point => point.Id).ToArray());
        await vm.FlushProfileWritesAsync();
        Assert.All(await fixture.ReadProfileAsync(), point => Assert.True(point.Anchor!.VerifiedForPrivateLaunch));
        manager.Close();

        OpenMenu(shell.Window, "StartOwnedScriptDebuggerMenuItem");
        var owned = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
        var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(owned.DataContext);
        Click(owned, owned.FindControl<CheckBox>("OwnedDebugCopyTracepoints")!);
        Click(owned, owned.FindControl<CheckBox>("OwnedDebugReviewConditions")!);
        Click(owned, owned.FindControl<Button>("OwnedDebugLaunch")!);
        await UiTestHost.WaitForAsync(() => debugger.IsReviewingConditions);
        Assert.Contains("Line 3 (exactly 1)\n$reading -eq 'Relay 07'", debugger.ConditionReviewText);
        Assert.Null(debugger.StopId);
        Click(owned, owned.FindControl<Button>("OwnedDebugApproveConditions")!);
        await UiTestHost.WaitForAsync(() => debugger.CanResume);
        var entry = debugger.StopId;
        Click(owned, owned.FindControl<Button>("OwnedDebugContinue")!);
        await UiTestHost.WaitForAsync(() => debugger.CanResume && debugger.StopId != entry);
        Assert.Contains(":3:", debugger.Location);
        Assert.Equal("Relay 07", Assert.Single(Assert.Single(debugger.TraceCaptures).Values).DisplayValue);
        Assert.Equal(before, runspace.Session.GetBreakpointSnapshot().OrderBy(point => point.Id).ToArray());
    }

    [AvaloniaTheory]
    [InlineData("document round trip")]
    [InlineData("edit then undo")]
    [InlineData("runspace round trip")]
    [InlineData("execution admitted")]
    [InlineData("disk differs")]
    [InlineData("selection retired")]
    public async Task LateVerificationCannotApproveAnUnchangedLookingTarget(string change)
    {
        using var fixture = new Fixture();
        await fixture.SeedAsync();
        var files = new GatedFiles(fixture.Script);
        var ct = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync(fixture.Profile,
            services => services.AddSingleton<IWorkspaceFileService>(files), persistBreakpoints: true);
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await vm.OpenDocumentFromPathAsync(fixture.Script, ct);
        var document = vm.SelectedDocument!;
        var row = Assert.Single(runspace.Breakpoints, point => point.IsTracepoint);
        var selected = true;
        var before = runspace.Session.GetBreakpointSnapshot().OrderBy(point => point.Id).ToArray();
        files.Armed = true;
        var verification = vm.VerifyPrivateBreakpointSourceAsync(runspace, row, () => selected, ct);
        try
        {
            Assert.False(await files.Started.Task.WaitAsync(TimeSpan.FromSeconds(8), ct));
            switch (change)
            {
                case "document round trip":
                    vm.NewDocumentCommand.Execute(null);
                    vm.SelectedDocument = document;
                    break;
                case "edit then undo":
                    document.Text = Source + "# unsaved edit\n";
                    document.Text = Source;
                    break;
                case "runspace round trip":
                    await vm.NewRunspaceCommand.ExecuteAsync(null);
                    vm.SelectedRunspace = runspace;
                    break;
                case "execution admitted":
                    runspace.CommandText = "'unrelated command'";
                    await vm.RunCommandCommand.ExecuteAsync(null);
                    await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Contains("unrelated command"));
                    break;
                case "selection retired":
                    selected = false;
                    break;
            }
        }
        finally
        {
            files.Reply.TrySetResult(change == "disk differs" ? Source + "# external edit\n" : Source);
        }
        await verification;
        Assert.Null(runspace.SourceBreakpointAnchors[row.Id].Witness);
        Assert.Equal(before, runspace.Session.GetBreakpointSnapshot().OrderBy(point => point.Id).ToArray());
        await vm.FlushProfileWritesAsync();
        Assert.All(await fixture.ReadProfileAsync(), point => Assert.False(point.Anchor!.VerifiedForPrivateLaunch));
    }

    private static void OpenMenu(MainWindow window, string name) =>
        window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static void Click(TopLevel root, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-private-breakpoint-verify-");
        private readonly JsonBreakpointWorkspaceStore _store = new();
        public string Script => Path.Combine(_root.FullName, "Relay station.ps1");
        public string Profile => Path.Combine(_root.FullName, "profile");

        public async Task SeedAsync()
        {
            var ct = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(Script, Source, ct);
            await _store.SaveAsync(Profile,
                [new("runspace1", BreakpointKind.Line, Script, 2, 0, true, Tracepoint: new("Station reading", ["reading"]),
                    Anchor: WorkspaceBreakpointAnchor.Capture(Source, 2)),
                 new("runspace1", BreakpointKind.Line, Script, 3, 0, true, Condition: "$reading -eq 'Relay 07'",
                    Anchor: WorkspaceBreakpointAnchor.Capture(Source, 3), HitFilter: new(BreakpointHitMode.Exactly, 1))], ct);
        }

        public Task<IReadOnlyList<SavedWorkspaceBreakpoint>> ReadProfileAsync() =>
            _store.LoadAsync(Profile, TestContext.Current.CancellationToken);

        public void Dispose() => _root.Delete(recursive: true);
    }

    private sealed class GatedFiles(string script) : IWorkspaceFileService
    {
        private readonly WorkspaceFileService _files = new();
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Armed { get; set; }

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (!Armed || filePath != script)
            {
                return _files.ReadAllTextAsync(filePath, cancellationToken);
            }
            Started.TrySetResult(Dispatcher.UIThread.CheckAccess());
            return Reply.Task;
        }

        public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _files.GetEntriesAsync(directoryPath, cancellationToken);

        public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _files.WriteAllTextAsync(filePath, content, cancellationToken);

        public Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
            CancellationToken cancellationToken = default) =>
            _files.WriteExistingTextIfUnchangedAsync(filePath, expectedText, content, cancellationToken);

        public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
            _files.CreateNewTextAsync(filePath, content, cancellationToken);
    }
}
