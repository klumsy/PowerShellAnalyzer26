using System.Diagnostics;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class WindowsNativeKeyboardScenarioUiTests
{
    [AvaloniaFact]
    public async Task GeneratedReleaseFixtureReplaysThroughTheWorkbenchAndRealEngine()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("psa-windows-keyboard-ui-");
        try
        {
            var scenario = await GenerateScenarioAsync(folder.FullName, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(Path.Combine(folder.FullName, "Profile"),
                workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
            var vm = shell.ViewModel;
            var window = shell.Window;
            var runspace = Assert.Single(vm.Runspaces);
            var document = Assert.Single(vm.Documents);
            Assert.Equal(scenario.SourcePath, document.SourcePath);
            Assert.Equal(scenario.Source, document.Text);
            Assert.NotNull(FindByAutomationId("PsaDocumentTitle"));

            runspace.CommandText = "Set-Location -LiteralPath '" + folder.FullName.Replace("'", "''", StringComparison.Ordinal) + "'";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CurrentLocationPath == folder.FullName);
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");

            Press(Key.E, PhysicalKey.E, RawInputModifiers.Control);
            Press(Key.End, PhysicalKey.End, RawInputModifiers.Control);
            for (var i = 0; i < scenario.CompletionTail.Length; i++) Press(Key.Left, PhysicalKey.ArrowLeft);
            Press(Key.Escape, PhysicalKey.Escape);
            Press(Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => FindByAutomationId("PsaCompletionDetails")?.IsEffectivelyVisible == true);
            Press(Key.Tab, PhysicalKey.Tab);
            await UiTestHost.WaitForAsync(() => document.Text == scenario.CompletedSource);
            Press(Key.S, PhysicalKey.S, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => !document.IsDirty && FileContains(scenario.SourcePath, scenario.CompletedSource));

            Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
            Press(Key.F6, PhysicalKey.F6);
            await WaitMarkerAsync("execution.txt", "PQ");
            Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
            for (var i = 0; i < 3; i++) Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.F7, PhysicalKey.F7);
            await WaitMarkerAsync("execution.txt", "PQL");
            var expected = "PQL";
            for (var number = 1; number <= 9; number++)
            {
                Press(Enum.Parse<Key>($"D{number}"), Enum.Parse<PhysicalKey>($"Digit{number}"), RawInputModifiers.Control);
                expected += number;
                await WaitMarkerAsync("execution.txt", expected);
            }

            Press(Key.P, PhysicalKey.P, RawInputModifiers.Control);
            var command = Assert.IsType<TextBox>(FindByAutomationId("PsaConsoleInput"));
            Assert.True(command.IsFocused);
            window.KeyTextInput(scenario.Command);
            Assert.Equal(scenario.Command, command.Text);
            Press(Key.Enter, PhysicalKey.Enter);
            await WaitMarkerAsync("command-focus.txt", "command bar");
            Press(Key.E, PhysicalKey.E, RawInputModifiers.Control);
            Press(Key.End, PhysicalKey.End, RawInputModifiers.Control);
            Press(Key.Up, PhysicalKey.ArrowUp);
            Press(Key.Up, PhysicalKey.ArrowUp);
            Press(Key.Home, PhysicalKey.Home);
            for (var i = 0; i < scenario.Selection.Length; i++)
                Press(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Assert.Equal(scenario.Selection, editor.SelectedText);
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            await WaitMarkerAsync("execution.txt", expected + "S");

            Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
            for (var i = 1; i < scenario.StopLine; i++) Press(Key.Down, PhysicalKey.ArrowDown);
            Press(Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => vm.StatusText == $"Breakpoint set at line {scenario.StopLine}.");
            Press(Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.Line == scenario.StopLine);
            Assert.Equal("entered", File.ReadAllText(Path.Combine(folder.FullName, "debug-entered.txt")));
            Assert.False(File.Exists(Path.Combine(folder.FullName, "debug-stepped.txt")));
            Assert.False(File.Exists(Path.Combine(folder.FullName, "debug-finished.txt")));
            Press(Key.F10, PhysicalKey.F10);
            await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.Line == scenario.StepLine);
            Assert.Equal("stepped", File.ReadAllText(Path.Combine(folder.FullName, "debug-stepped.txt")));
            Assert.False(File.Exists(Path.Combine(folder.FullName, "debug-finished.txt")));
            var footer = Assert.IsType<TextBlock>(FindByAutomationId("PsaDebuggerStatus"));
            Assert.StartsWith($"Paused at {Path.GetFileName(scenario.SourcePath)}:{scenario.StepLine}:",
                AutomationProperties.GetName(footer));
            await UiTestHost.CaptureAsync(window, "windows-keyboard-fixture-offscreen-step.png", shell.ContentRoot);
            Press(Key.F5, PhysicalKey.F5);
            await WaitMarkerAsync("debug-finished.txt", "finished");

            Control? FindByAutomationId(string id) => window.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
                AutomationProperties.GetAutomationId(control) == id);

            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
            }

            Task WaitMarkerAsync(string file, string value) => UiTestHost.WaitForAsync(() =>
            {
                var path = Path.Combine(folder.FullName, file);
                return !runspace.IsBusy && FileContains(path, value);
            });
        }
        finally { folder.Delete(recursive: true); }
    }

    private static bool FileContains(string path, string expected)
    {
        try { return File.Exists(path) && File.ReadAllText(path) == expected; }
        catch (IOException) { return false; }
    }

    private static async Task<Scenario> GenerateScenarioAsync(string directory, CancellationToken token)
    {
        var start = new ProcessStartInfo("pwsh")
        {
            WorkingDirectory = TestPaths.FindRepoRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.Environment["PSA_KEYBOARD_SCENARIO_ROOT"] = directory;
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", """
            $ErrorActionPreference = 'Stop'
            . ./eng/windows/NativeKeyboardReplay.ps1
            $scenario = New-NativeKeyboardScenario $env:PSA_KEYBOARD_SCENARIO_ROOT
            Initialize-NativeKeyboardScenario $scenario (Join-Path $env:PSA_KEYBOARD_SCENARIO_ROOT 'Profile')
            ConvertTo-Json -InputObject $scenario -Compress
            """ })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch fixture generator.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(token);
            var errors = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            Assert.True(process.ExitCode == 0, await errors);
            return JsonSerializer.Deserialize<Scenario>(await output) ?? throw new InvalidDataException("Missing keyboard scenario.");
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    private sealed record Scenario(string SourcePath, string Source, string CompletedSource, string CompletionTail,
        string Selection, string Command, int StopLine, int StepLine);
}
