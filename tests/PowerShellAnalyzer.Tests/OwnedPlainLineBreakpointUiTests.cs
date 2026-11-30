using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedPlainLineBreakpointUiTests
{
    [AvaloniaFact]
    public async Task ContinueHitsCopiedF9LineBreakpointBeforeEitherAssignment()
    {
        const int targetLine = 2;
        const int firstColumn = 5;
        const string result = "owned result: 41, 42";
        const string script = """
            $first = 0
                $first = 41; $second = $first + 1
            "owned result: $first, $second"
            """;
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-owned-plain-line-");
        try
        {
            var path = Path.Combine(directory.FullName, "Two assignments.ps1");
            await File.WriteAllTextAsync(path, script, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var workbench = shell.ViewModel;
            var owner = Assert.Single(workbench.Runspaces);
            await workbench.OpenDocumentFromPathAsync(path, token);
            var document = Assert.IsType<DocumentTabViewModel>(workbench.SelectedDocument);
            Assert.Equal(path, document.SourcePath);
            Assert.False(document.IsDirty);

            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
            await UiTestHost.WaitForAsync(() => editor.Text == script);
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = editor.Document.GetLineByNumber(targetLine).Offset;
            shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            shell.Window.KeyRelease(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.SequenceEqual([targetLine]) &&
                !workbench.ToggleBreakpointCommand.IsRunning);
            var original = Assert.Single(owner.Session.GetBreakpointSnapshot());
            Assert.Equal(BreakpointKind.Line, original.Kind);
            Assert.Equal((targetLine, 0, 0), (original.Line, original.Column, original.HitCount));
            Assert.True(original.Enabled);
            Assert.False(original.HasCustomAction);

            shell.Window.FindControl<MenuItem>("StartOwnedScriptDebuggerMenuItem")!
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var window = Assert.Single(shell.Window.OwnedWindows.OfType<OwnedScriptDebuggerWindow>());
            window.Width = 640;
            window.Height = 480;
            var debugger = Assert.IsType<OwnedScriptDebuggerViewModel>(window.DataContext);
            Assert.Equal(path, debugger.SourcePath);
            var copy = window.FindControl<CheckBox>("OwnedDebugCopyBreakpoints")!;
            Assert.True(copy.IsEffectivelyVisible);
            Assert.True(copy.IsChecked);

            await ClickAsync(window, "OwnedDebugLaunch");
            await UiTestHost.WaitForAsync(() => debugger.CanResume || debugger.CanReplace);
            Assert.True(debugger.CanResume, $"Expected the entry stop, got {debugger.Status}: {debugger.Notice}");
            Assert.StartsWith($"{Path.GetFileName(path)}:1:", debugger.Location);
            var entryStop = debugger.StopId;

            await ClickAsync(window, "OwnedDebugContinue");
            await UiTestHost.WaitForAsync(() => (debugger.CanResume && debugger.StopId != entryStop) || debugger.CanReplace);
            Assert.True(debugger.CanResume, $"Expected a copied breakpoint stop, got {debugger.Status}: {debugger.Notice}");
            Assert.Equal($"{Path.GetFileName(path)}:{targetLine}:{firstColumn}", debugger.Location);
            Assert.Contains("Verified workspace breakpoint", debugger.Notice);
            Assert.Contains(debugger.Locals, local => local.Name == "first" && local.Value == "0");
            Assert.DoesNotContain(debugger.Locals, local => local.Name == "second");
            Assert.DoesNotContain(result, debugger.Output);
            AssertOriginalRunspaceUnchanged();

            var source = window.FindControl<OwnedCapturedSourceEditor>("OwnedDebugSource")!;
            await UiTestHost.WaitForAsync(() => source.Excerpt is
                    { IsExecution: true, MarkedLine: targetLine, MarkedColumn: firstColumn } &&
                window.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Text == debugger.Notice));
            Assert.Equal(new Size(640, 480), window.ClientSize);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window,
                "owned-plain-line-breakpoint-640x480.png", shell.ContentRoot)));

            var breakpointStop = debugger.StopId;
            await ClickAsync(window, "OwnedDebugContinue");
            await UiTestHost.WaitForAsync(() => debugger.CanReplace || (debugger.CanResume && debugger.StopId != breakpointStop));
            Assert.Equal("Completed", debugger.Status);
            Assert.Null(debugger.StopId);
            Assert.Contains(result, window.FindControl<TextBox>("OwnedDebugOutput")!.Text);
            AssertOriginalRunspaceUnchanged();

            void AssertOriginalRunspaceUnchanged()
            {
                Assert.Same(owner, Assert.Single(workbench.Runspaces));
                Assert.False(owner.IsDebuggerStopped);
                Assert.Equal(original, Assert.Single(owner.Session.GetBreakpointSnapshot()));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task ClickAsync(Window window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
            button.Bounds.Width > 0 && button.Bounds.Height > 0);
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
