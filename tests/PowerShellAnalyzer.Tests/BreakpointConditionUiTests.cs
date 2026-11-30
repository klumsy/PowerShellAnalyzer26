using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class BreakpointConditionUiTests
{
    [AvaloniaFact]
    public async Task EditsPausedBreakpointInItsOwnerAndRunsUnsavedSourceUntilItIsExplicitlySaved()
    {
        const string saved = """
            function Invoke-Target {
                foreach ($item in 1..3) {
                    "saved-item=$item"
                }
            }
            $callerValue = 'from-caller'
            Invoke-Target
            'done'
            """;
        var ct = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-breakpoint-ui-");
        var path = Path.Combine(directory.FullName, "breakpoint-condition.ps1");
        try
        {
            await File.WriteAllTextAsync(path, saved, ct);
            await using var shell = await UiTestHost.LaunchMainWindowAsync(directory.FullName);
            var vm = shell.ViewModel;
            var owner = Assert.Single(vm.Runspaces);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var other = Assert.IsType<RunspaceTabViewModel>(vm.SelectedRunspace);
            Assert.NotSame(owner, other);
            vm.SelectedRunspace = owner;
            await vm.OpenDocumentFromPathAsync(path, ct);
            var document = Assert.IsType<DocumentTabViewModel>(vm.SelectedDocument);
            var dirty = saved.Replace("saved-item", "dirty-item", StringComparison.Ordinal);
            document.Text = dirty;
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
            await UiTestHost.WaitForAsync(() => editor.Text == dirty);
            editor.TextArea.Focus();
            editor.CaretOffset = dirty.IndexOf("\"dirty-item", StringComparison.Ordinal);
            Press(shell.Window, Key.F9, PhysicalKey.F9);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.SequenceEqual([3]));
            var breakpoint = Assert.Single(owner.Breakpoints);
            var nativeId = breakpoint.Id;

            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => owner.IsDebuggerStopped && document.CurrentExecutionLine == 3 &&
                owner.DebuggerLocals.Any(local => local.Name == "item" && local.DisplayValue == "1"));
            var caller = owner.CallStackFrames.Single(frame => frame.FrameInfo.Locals.Any(local => local.Name == "callerValue"));
            owner.SelectedCallStackFrame = caller;
            await UiTestHost.WaitForAsync(() => document.CaretLine == 7);

            var menuItem = shell.Window.FindControl<MenuItem>("BreakpointsMenuItem")!;
            var debugMenu = Assert.IsType<MenuItem>(menuItem.Parent);
            Click(shell.Window, debugMenu);
            await UiTestHost.WaitForAsync(() => debugMenu.IsSubMenuOpen && menuItem.Bounds.Width > 0);
            Click(TopLevel.GetTopLevel(menuItem)!, menuItem);
            var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
            var grid = manager.FindControl<DataGrid>("BreakpointGrid")!;
            var edit = manager.FindControl<Button>("EditBreakpointConditionButton")!;
            Assert.False(edit.IsEffectivelyEnabled);
            await SelectRowAsync();
            Assert.True(edit.IsEffectivelyEnabled);

            var (dialog, input) = await OpenConditionAsync();
            Assert.Equal($"{owner.Name} / breakpoint-condition.ps1:3", dialog.FindControl<TextBlock>("ConditionLocation")!.Text);
            dialog.KeyTextInput("$item -eq (");
            Press(dialog, Key.Enter, PhysicalKey.Enter);
            var error = dialog.FindControl<TextBlock>("ConditionError")!;
            await UiTestHost.WaitForAsync(() => error.IsVisible && input.IsFocused);
            Assert.False(string.IsNullOrWhiteSpace(error.Text));
            Assert.Null(breakpoint.Condition);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "breakpoint-condition.png", shell.ContentRoot)));
            Press(dialog, Key.Escape, PhysicalKey.Escape);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && edit.IsFocused);
            Assert.Same(breakpoint, grid.SelectedItem);
            Assert.Same(caller, owner.SelectedCallStackFrame);

            (dialog, input) = await OpenConditionAsync();
            Assert.True(string.IsNullOrEmpty(input.Text));
            const string condition = "$item -eq 3";
            dialog.KeyTextInput(condition);
            vm.SelectedRunspace = other;
            Press(dialog, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && breakpoint.Condition == condition);
            Assert.Same(other, vm.SelectedRunspace);
            Assert.Empty(other.Breakpoints);
            Assert.Same(breakpoint, Assert.Single(owner.Breakpoints));
            Assert.Equal(saved, await File.ReadAllTextAsync(path, ct));
            Assert.True(document.IsDirty);

            vm.SelectedRunspace = owner;
            owner.SelectedCallStackFrame = caller;
            await UiTestHost.WaitForAsync(() => document.CaretLine == 7);
            await SelectRowAsync();
            await UiTestHost.WaitForAsync(() => grid.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == condition));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "breakpoint-manager-condition.png", shell.ContentRoot)));
            Click(manager, manager.FindControl<Button>("GoToBreakpointButton")!);
            await UiTestHost.WaitForAsync(() => document.CaretLine == 3);
            Assert.Same(caller, owner.SelectedCallStackFrame);
            Assert.Same(document, vm.SelectedDocument);
            Assert.Equal(dirty, document.Text);
            Assert.Equal(3, document.CurrentExecutionLine);

            shell.Window.Focus();
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => owner.IsDebuggerStopped &&
                owner.DebuggerLocals.Any(local => local.Name == "item" && local.DisplayValue == "3"));
            Assert.Equal(3, document.CurrentExecutionLine);
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy);
            Assert.Contains("dirty-item=2", owner.ConsoleTranscript, StringComparison.Ordinal);
            Assert.Contains("done", owner.ConsoleTranscript, StringComparison.Ordinal);
            Assert.Equal(saved, await File.ReadAllTextAsync(path, ct));

            Press(shell.Window, Key.S, PhysicalKey.S, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => !document.IsDirty);
            Assert.Equal(dirty, await File.ReadAllTextAsync(path, ct));
            Assert.Same(breakpoint, Assert.Single(owner.Breakpoints));
            Assert.Equal(nativeId, breakpoint.Id);
            Assert.Equal(path, breakpoint.Path);
            Assert.Equal(condition, breakpoint.Condition);

            (dialog, input) = await OpenConditionAsync();
            Assert.Equal(condition, input.SelectedText);
            Press(dialog, Key.Back, PhysicalKey.Backspace);
            Press(dialog, Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && breakpoint.Condition is null);
            Assert.Same(breakpoint, grid.SelectedItem);

            (dialog, input) = await OpenConditionAsync();
            dialog.KeyTextInput("$item -gt 1");
            var picker = dialog.FindControl<ComboBox>("HitModePicker")!;
            var count = dialog.FindControl<TextBox>("HitCountInput")!;
            Assert.False(count.IsEffectivelyEnabled);
            Click(dialog, picker);
            var every = picker.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, BreakpointHitMode.Multiple));
            await UiTestHost.WaitForAsync(() => picker.IsDropDownOpen && every.Bounds.Width > 0 && TopLevel.GetTopLevel(every) is not null);
            Click(TopLevel.GetTopLevel(every)!, every);
            await UiTestHost.WaitForAsync(() => !picker.IsDropDownOpen && count.IsEffectivelyEnabled);
            Assert.True(count.Focus());
            dialog.KeyTextInput("0");
            Press(dialog, Key.Enter, PhysicalKey.Enter);
            var countError = dialog.FindControl<TextBlock>("ConditionError")!;
            await UiTestHost.WaitForAsync(() => countError.IsVisible && count.IsFocused);
            Assert.Contains("positive whole number", countError.Text, StringComparison.Ordinal);
            Assert.Null(breakpoint.HitFilter);
            count.SelectAll();
            dialog.KeyTextInput("2");
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "breakpoint-hit-filter.png", shell.ContentRoot)));
            Press(dialog, Key.Enter, PhysicalKey.Enter);
            var expectedRule = new BreakpointHitFilter(BreakpointHitMode.Multiple, 2);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && breakpoint.HitFilter == expectedRule);
            Assert.Equal("Every 2 hits; $item -gt 1", breakpoint.ActionLabel);
            Assert.False(breakpoint.CanEditTracepoint);
            Assert.Equal(nativeId, breakpoint.Id);
            manager.Close();
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => owner.IsDebuggerStopped &&
                owner.DebuggerLocals.Any(local => local.Name == "item" && local.DisplayValue == "2"));
            Assert.Equal(2, breakpoint.HitCount);
            Press(shell.Window, Key.F5, PhysicalKey.F5);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy);

            async Task SelectRowAsync()
            {
                await UiTestHost.WaitForAsync(() => grid.GetVisualDescendants().OfType<DataGridRow>()
                    .Any(row => ReferenceEquals(row.DataContext, breakpoint) && row.Bounds.Width > 0));
                var row = grid.GetVisualDescendants().OfType<DataGridRow>().Single(row => ReferenceEquals(row.DataContext, breakpoint));
                Click(manager, row, new Point(20, row.Bounds.Height / 2));
                await UiTestHost.WaitForAsync(() => ReferenceEquals(grid.SelectedItem, breakpoint));
            }

            async Task<(BreakpointConditionWindow Window, TextBox Input)> OpenConditionAsync()
            {
                Click(manager, edit);
                var window = Assert.Single(manager.OwnedWindows.OfType<BreakpointConditionWindow>());
                var expression = window.FindControl<TextBox>("ConditionInput")!;
                await UiTestHost.WaitForAsync(() => expression.IsFocused);
                return (window, expression);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Click(TopLevel root, Control target, Point? local = null)
    {
        var point = target.TranslatePoint(local ?? new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), root);
        Assert.True(point.HasValue, $"Could not locate {target} relative to {root}");
        root.MouseDown(point.Value, MouseButton.Left);
        root.MouseUp(point.Value, MouseButton.Left);
    }

    private static void Press(TopLevel target, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None) =>
        target.KeyPress(key, modifiers, physicalKey, null);
}
