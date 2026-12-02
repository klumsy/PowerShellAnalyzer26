using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class StatementBreakpointTests
{
    private const string Source = "# Relay calculation\n$reading = 24; $reading += 7; $reading *= 2\n$reading\n";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeRuleArmsOnlyForReviewedDebugAndStopsBeforeTheExactStatement(bool draft)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        var directory = Directory.CreateTempSubdirectory("psa-statement-native-");
        try
        {
            var path = Path.Combine(directory.FullName, "Relay.ps1");
            await File.WriteAllTextAsync(path, draft ? "'different disk version'" : Source, token);
            var offset = Source.IndexOf("$reading +=", StringComparison.Ordinal);
            await using var session = new PowerShellSession("statement-breakpoint");
            var position = Assert.IsType<StatementBreakpointPosition>(
                await session.ResolveStatementBreakpointAsync(Source, 2, offset + 4, token));
            Assert.Equal(new StatementBreakpointPosition(2, 16, 8), position);
            Assert.Null(await session.ResolveStatementBreakpointAsync(Source, 1, 3, token));
            const string nonImporting = "using module './not-installed.psd1'\nWrite-Output 3";
            Assert.Equal(new StatementBreakpointPosition(2, 1, 12),
                await session.ResolveStatementBreakpointAsync(nonImporting, 2, nonImporting.IndexOf("Output", StringComparison.Ordinal), token));
            var context = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
            var point = Assert.IsType<BreakpointInfo>(await session.TryAddConfiguredLineBreakpointAsync(path, 2,
                new("$reading -eq 24", Column: position.Column), context, cancellationToken: token));
            Assert.True(point.IsBindingSuppressed);
            var third = Assert.IsType<StatementBreakpointPosition>(await session.ResolveStatementBreakpointAsync(
                Source, 2, Source.IndexOf("$reading *=", StringComparison.Ordinal), token));
            var lastPoint = Assert.IsType<BreakpointInfo>(await session.TryAddConfiguredLineBreakpointAsync(path, 2,
                new(Column: third.Column), context, cancellationToken: token));
            Assert.Null(await session.TryAddConfiguredLineBreakpointAsync(path, 2, new(Column: third.Column),
                context, cancellationToken: token));

            var invocation = $"& '{path.Replace("'", "''", StringComparison.Ordinal)}'";
            var request = new ExecutionRequest(invocation, ExecutionKind.File, "Relay debug", path, StartInDebugger: true,
                ExpectedSavedFileText: draft ? null : Source, FileTextOverride: draft ? Source : null,
                LineBreakpointTargets: [new(point.Id, 2, ExactStatement: true), new(lastPoint.Id, 2, ExactStatement: true)]);
            var debug = await session.ExecuteAsync(request, token);
            var hits = new List<(int Column, int Id, int Reading)>();
            await foreach (var item in debug.ReadAllAsync(token))
            {
                if (item is DebuggerStoppedEvent stopped)
                {
                    Assert.Equal(2, stopped.StopInfo.Line);
                    hits.Add((stopped.StopInfo.Column, Assert.Single(stopped.StopInfo.Breakpoints).Id,
                        Assert.IsType<int>(Assert.Single(stopped.StopInfo.Locals, local => local.Name == "reading").RawValue)));
                    Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stopped.StopInfo.StopId, token));
                }
                else if (item is ExecutionCompletedEvent completed)
                    Assert.Equal(62, Assert.Single(completed.Summary.OutputObjects));
            }

            Assert.Equal([(position.Column, point.Id, 24), (third.Column, lastPoint.Id, 31)], hits);
            Assert.All(session.GetBreakpointSnapshot(), finished =>
            {
                Assert.True(finished.IsBindingSuppressed);
                Assert.Equal(1, finished.HitCount);
            });
            var ordinary = await session.ExecuteAsync(new ExecutionRequest(invocation), token);
            await foreach (var item in ordinary.ReadAllAsync(token)) Assert.IsNotType<DebuggerStoppedEvent>(item);
            Assert.All(session.GetBreakpointSnapshot(), finished => Assert.Equal(1, finished.HitCount));
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task MenuShowsExactRuleSeparatelyFromF9AndRebindsAfterEditingTheSavedSource()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-statement-editor-");
        try
        {
            var path = Path.Combine(directory.FullName, "Relay.ps1");
            await File.WriteAllTextAsync(path, Source, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            var runspace = vm.SelectedRunspace!;
            await vm.OpenDocumentFromPathAsync(path, token);
            var document = vm.SelectedDocument!;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            Assert.True(editor.TextArea.Focus());
            editor.CaretOffset = Source.IndexOf("$reading +=", StringComparison.Ordinal) + 3;
            window.FindControl<MenuItem>("StatementBreakpointMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<BreakpointConditionWindow>().Any());
            var review = Assert.Single(window.OwnedWindows.OfType<BreakpointConditionWindow>());
            Assert.EndsWith("Relay.ps1:2:16", review.FindControl<TextBlock>("ConditionLocation")!.Text);
            review.FindControl<TextBox>("ConditionInput")!.Text = "$reading -eq 24";
            review.FindControl<Button>("ApplyConditionButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => !review.IsVisible && document.StatementBreakpointMarks.Count == 1);
            var rule = Assert.Single(runspace.Breakpoints);
            Assert.Equal("2:16", rule.Location);
            Assert.False(rule.IsUnbound);
            Assert.Empty(document.LineWideBreakpointTints);

            Assert.True(editor.TextArea.Focus());
            window.KeyPress(Key.F9, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.F9, null);
            window.KeyRelease(Key.F9, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.F9, null);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<BreakpointConditionWindow>().Any());
            var reopened = Assert.Single(window.OwnedWindows.OfType<BreakpointConditionWindow>());
            Assert.Equal("$reading -eq 24", reopened.FindControl<TextBox>("ConditionInput")!.Text);
            reopened.Close();
            Assert.True(editor.TextArea.Focus());
            window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            window.KeyRelease(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            await UiTestHost.WaitForAsync(() => runspace.Breakpoints.Count == 2 && vm.ToggleBreakpointCommand.IsRunning == false);
            Assert.Equal(0, Assert.Single(runspace.Breakpoints, point => point.Id != rule.Id).Column);
            window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            window.KeyRelease(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            await UiTestHost.WaitForAsync(() => runspace.Breakpoints.Count == 1);
            Assert.Same(rule, Assert.Single(runspace.Breakpoints));

            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped);
            Assert.Equal((2, 16), (runspace.CurrentDebuggerStop!.Line, runspace.CurrentDebuggerStop.Column));
            Assert.Equal("Statement breakpoint", runspace.DebuggerStopReason);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "statement-breakpoint-exact-column.png", shell.ContentRoot)));
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.True(rule.NativeDefinition.IsBindingSuppressed);

            var changed = Source.Replace("; $reading +=", ";     $reading +=", StringComparison.Ordinal);
            document.Text = changed;
            Assert.True(rule.IsUnbound);
            Assert.Empty(document.StatementBreakpointMarks);
            document.Text = Source;
            Assert.False(rule.IsUnbound);
            document.Text = changed;
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.Null(runspace.CurrentDebuggerStop);
            Assert.Equal(1, rule.HitCount);

            Assert.True(editor.TextArea.Focus());
            window.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, null);
            window.KeyRelease(Key.S, RawInputModifiers.Control, PhysicalKey.S, null);
            await UiTestHost.WaitForAsync(() => !document.IsDirty);
            editor.CaretOffset = changed.IndexOf("$reading +=", StringComparison.Ordinal) + 4;
            await vm.RebindSourceBreakpointAtCaretAsync(runspace, rule);
            Assert.False(rule.IsUnbound);
            Assert.True(rule.NativeDefinition.IsBindingSuppressed);
            Assert.Equal("2:20", rule.Location);
            Assert.Equal("$reading -eq 24", rule.Condition);
            await vm.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.Column == 20);
            Assert.Equal(rule.Id, Assert.Single(runspace.CurrentDebuggerStop!.Breakpoints).Id);
            await vm.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ReloadsTheSavedColumnButDoesNotInferItForChangedDiskText()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-statement-profile-");
        try
        {
            var path = Path.Combine(directory.FullName, "Relay.ps1");
            var profile = Path.Combine(directory.FullName, "profile");
            await File.WriteAllTextAsync(path, Source, token);
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile, persistBreakpoints: true))
            {
                var vm = shell.ViewModel;
                await vm.OpenDocumentFromPathAsync(path, token);
                var captured = vm.CaptureSourceLineBreakpointTarget(vm.SelectedDocument!, 2)!;
                var target = await vm.ResolveSourceStatementBreakpointTargetAsync(captured, Source.IndexOf("$reading +=", StringComparison.Ordinal));
                Assert.NotNull(target);
                Assert.Null(await vm.AddSourceLineBreakpointAsync(target, new("$reading -eq 24")));
                await vm.FlushProfileWritesAsync();
            }
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile, persistBreakpoints: true))
            {
                var vm = shell.ViewModel;
                var runspace = vm.SelectedRunspace!;
                await vm.OpenDocumentFromPathAsync(path, token);
                var rule = Assert.Single(runspace.Breakpoints);
                Assert.Equal("2:16", rule.Location);
                Assert.True(rule.NativeDefinition.IsBindingSuppressed);
                Assert.Single(vm.SelectedDocument!.StatementBreakpointMarks);
                await vm.DebugDocumentCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => runspace.CurrentDebuggerStop?.Column == 16);
                await vm.ContinueDebugCommand.ExecuteAsync(null);
                await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            }
            await File.WriteAllTextAsync(path, "# shifted outside the app\n" + Source, token);
            await using (var shell = await UiTestHost.LaunchMainWindowAsync(profile, persistBreakpoints: true))
            {
                var vm = shell.ViewModel;
                await vm.OpenDocumentFromPathAsync(path, token);
                var rule = Assert.Single(vm.SelectedRunspace!.Breakpoints);
                Assert.True(rule.IsUnbound);
                Assert.Equal(16, rule.Column);
                Assert.Equal("$reading -eq 24", rule.Condition);
                Assert.Empty(vm.SelectedDocument!.StatementBreakpointMarks);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task PortableSetPreservesTheColumnWithoutArmingItOnImport()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            var path = Path.Combine(directory.FullName, "Relay.ps1");
            await File.WriteAllTextAsync(path, Source, token);
            await using var session = new PowerShellSession("statement-export");
            var context = Assert.IsAssignableFrom<BreakpointEditContext>(session.CaptureBreakpointEditContext(null));
            var point = Assert.IsType<BreakpointInfo>(await session.TryAddConfiguredLineBreakpointAsync(path, 2,
                new("$reading -eq 24", Column: 16), context, cancellationToken: token));
            var set = Assert.IsType<BreakpointSetExport>(await session.TryExportBreakpointSetAsync(directory.FullName,
                [new(point, Source, null, IsExactStatement: true)], context, token));
            var entry = Assert.Single(set.Entries);
            Assert.Equal(16, entry.Column);
            Assert.True(await session.TryRemoveBreakpointAsync(point.Id, context, token));
            var imported = Assert.Single((await session.TryImportBreakpointSetAsync(directory.FullName, [entry], context, token))!);
            Assert.Equal(Source, imported.SavedText);
            Assert.Equal("$reading -eq 24", imported.Point.Condition);
            Assert.Equal(16, imported.Point.Column);
            Assert.False(imported.Point.Enabled);
            Assert.True(imported.Point.IsBindingSuppressed);
        }
        finally { directory.Delete(recursive: true); }
    }
}
