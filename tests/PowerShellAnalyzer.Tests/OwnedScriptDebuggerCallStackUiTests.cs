using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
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
    public async Task PrivateCallStackMenuUsesThePointedFrameAndRejectsARetiredStop()
    {
        using var files = new ScriptFile("'entry'\n'caller'\n");
        var launcher = new ControlledLauncher();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IOwnedScriptDebugLauncher>(launcher));
        var token = TestContext.Current.CancellationToken;
        await shell.ViewModel.OpenDocumentFromPathAsync(files.Path, token);
        var (window, debugger) = OpenOwned(shell.Window);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var stack = window.FindControl<DataGrid>("OwnedDebugFrames")!;
        var source = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
        var clipboard = window.Clipboard!;
        debugger.Launch();
        await launcher.Launched.Task.WaitAsync(token);
        SendStop(61, "Leaf");
        await UiTestHost.WaitForAsync(() => debugger.StopId == 61 && debugger.CanResume);
        var caller = Assert.Single(debugger.Frames, frame => frame.Index == 1);
        var row = await GetRowAsync(caller);
        var before = debugger.Location;
        var view = await OpenRowActionAsync(row, "Show Captured Source");
        ClickMenuItem(view);
        await UiTestHost.WaitForAsync(() => source.TextArea.IsFocused && ReferenceEquals(debugger.SelectedFrame, caller));
        Assert.Same(caller.Excerpt, source.Excerpt);
        Assert.Equal(before, debugger.Location);
        Assert.Equal(61, debugger.StopId);

        var copy = await OpenRowActionAsync(row, "Copy Captured Call Stack");
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "owned-callstack-menu-640.png", shell.ContentRoot)));
        ClickMenuItem(copy);
        var trace = await clipboard.TryGetTextAsync();
        Assert.Contains("Frame: #0 Leaf", trace);
        Assert.Contains("Frame: #1 Invoke-RelaySamplingWorkflow", trace);
        Assert.DoesNotContain("HostWrapper", trace);

        Assert.True(stack.Focus(NavigationMethod.Tab));
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        var obsolete = await WaitForRowActionAsync(row, "Copy Frame");
        await clipboard.SetTextAsync("unchanged");
        SendStop(62, "NewLeaf");
        await UiTestHost.WaitForAsync(() => debugger.StopId == 62 && row.ContextMenu is null);
        obsolete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("unchanged", await clipboard.TryGetTextAsync());
        Assert.Equal("NewLeaf", debugger.SelectedFrame?.FunctionName);

        void SendStop(long id, string name)
        {
            var active = new DebugCallStackFrameInfo(0, name, files.Path, 1, 1, "", []) { DataTips = new("'entry'\n'caller'", []) };
            var caller = new DebugCallStackFrameInfo(1, "Invoke-RelaySamplingWorkflow", files.Path, 2, 1, "", [])
                { DataTips = active.DataTips };
            var wrapper = new DebugCallStackFrameInfo(2, "HostWrapper", files.Path, 3, 1, "", []) { IsHostInfrastructure = true };
            launcher.SendStop(new(files.Path, 1, 1, name, name, 0, [], [active, caller, wrapper], []) { StopId = id });
        }

        async Task<DataGridRow> GetRowAsync(OwnedScriptDebuggerViewModel.Frame frame)
        {
            DataGridRow? target = null;
            await UiTestHost.WaitForAsync(() => (target = stack.GetVisualDescendants().OfType<DataGridRow>().SingleOrDefault(row =>
                ReferenceEquals(row.DataContext, frame))) is { Bounds.Height: > 0 });
            return target!;
        }

        async Task<MenuItem> OpenRowActionAsync(DataGridRow target, string label)
        {
            var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            return await WaitForRowActionAsync(target, label);
        }

        static async Task<MenuItem> WaitForRowActionAsync(DataGridRow target, string label)
        {
            MenuItem? option = null;
            await UiTestHost.WaitForAsync(() => target.ContextMenu is { IsOpen: true } menu &&
                (option = menu.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Header, label))) is { Bounds.Width: > 0 });
            return option!;
        }

        static void ClickMenuItem(MenuItem item)
        {
            var host = TopLevel.GetTopLevel(item)!;
            var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), host)!.Value;
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
        }
    }
}
