using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class InspectorSheetShareUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharesOnlyVisibleCapturedRowsAndRejectsAStaleSave(bool docked)
    {
        var folder = Directory.CreateTempSubdirectory("psa-property-export-");
        var token = TestContext.Current.CancellationToken;
        var picker = new Picker();
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
            var (window, owner) = (shell.Window, shell.ViewModel);
            window.Width = 1100;
            window.Height = 760;
            var runspace = Assert.Single(owner.Runspaces);
            runspace.CommandText = """
                $global:sheetShareReads = 0
                $config = [pscustomobject]@{
                    Name = 'Coastal relay'
                    Connection = [pscustomobject]@{
                        ShareStatus = '=relay-ready'
                        ShareEndpoint = 'west, "primary"'
                        Password = 'hidden fixture value'
                    }
                    Unrelated = 'should not export'
                }
                $config | Add-Member ScriptProperty ShareProbe { $global:sheetShareReads++; 'not captured' }
                $config
                """;
            await owner.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.CurrentInspectorSnapshot is { IsPreview: false } &&
                runspace.InspectorEntries.Any(entry => entry.Name == "ShareProbe"));
            var inspector = window.FindControl<InspectorToolView>("InspectorPropertiesView")!;
            if (docked)
            {
                var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
                Click(workspace.FindControl<ToggleButton>("DockPropertiesButton")!);
                await UiTestHost.WaitForAsync(() => workspace.FindControl<Border>("OutputPropertiesPane")!.IsVisualAncestorOf(inspector));
            }

            var filter = inspector.FindControl<TextBox>("InspectorPropertyFilter")!;
            filter.Text = "share";
            await UiTestHost.WaitForAsync(() => runspace.InspectorSheetItems.OfType<InspectorInlineRowViewModel>().Count() == 2);
            var target = runspace.SelectedInspectorTarget;
            var snapshot = runspace.CurrentInspectorSnapshot;
            var transcript = runspace.ConsoleTranscript;
            var delivery = runspace.LatestExecutionRequestId;
            var origin = runspace.InspectorSheetSelection;
            var session = Assert.IsType<PowerShellSession>(runspace.Session);
            // Normal PowerShell output formatting can already have read the property.
            var getterReads = session.NativeRunspace.SessionStateProxy.GetVariable("sheetShareReads");
            var layout = inspector.FindControl<Button>("InspectorPropertyLayoutButton")!;
            var flyout = Assert.IsType<MenuFlyout>(layout.Flyout);
            flyout.ShowAt(layout);
            var action = Assert.Single(flyout.Items.OfType<MenuItem>(), entry => Equals(entry.Header, "Share Visible Properties..."));
            await UiTestHost.WaitForAsync(() => action.Bounds.Width > 0);
            Click(action);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<InspectorSheetShareWindow>().Any());
            var review = Assert.Single(window.OwnedWindows.OfType<InspectorSheetShareWindow>());
            var report = Assert.IsType<InspectorSheetShare>(review.DataContext);
            Assert.Equal(["$.Connection", "$.Connection.ShareStatus", "$.Connection.ShareEndpoint", "$.ShareProbe"],
                report.Rows.Select(row => row.Path));
            Assert.StartsWith("Not read", report.Rows[^1].Value, StringComparison.Ordinal);
            Assert.DoesNotContain(report.Rows, row => row.Value.Contains("hidden fixture", StringComparison.Ordinal));
            var grid = review.FindControl<DataGrid>("SharePropertyGrid")!;
            review.Width = review.MinWidth;
            await UiTestHost.WaitForAsync(() => grid.GetVisualDescendants().OfType<DataGridRow>().Count(row => row.Bounds.Height > 0) >= 4);
            if (!docked)
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(review, "properties-sheet-share.png", shell.ContentRoot)));

            var notice = review.FindControl<TextBlock>("ShareNotice")!;
            Click(review.FindControl<Button>("ShareCopy")!);
            await UiTestHost.WaitForAsync(() => notice.Text == "Copied 4 property rows.");
            var copied = (await review.Clipboard!.TryGetTextAsync())!;
            Assert.StartsWith("Path\tValue\tType\r\n", copied, StringComparison.Ordinal);
            Assert.Contains("$.Connection.ShareStatus\t\"'=relay-ready\"\tString", copied, StringComparison.Ordinal);
            Assert.Contains("$.Connection.ShareEndpoint\t\"west, \"\"primary\"\"\"\tString", copied, StringComparison.Ordinal);

            var csv = Path.Combine(folder.FullName, "properties.csv");
            picker.Next = Task.FromResult<string?>(csv);
            var save = review.FindControl<Button>("ShareSave")!;
            Click(save);
            await UiTestHost.WaitForAsync(() => notice.Text == "Saved 4 property rows to properties.csv.");
            var exported = await File.ReadAllTextAsync(csv, token);
            Assert.StartsWith("Path,Value,Type\r\n", exported, StringComparison.Ordinal);
            Assert.Contains("$.Connection.ShareStatus,\"'=relay-ready\",String", exported, StringComparison.Ordinal);
            Assert.DoesNotContain("Unrelated", exported, StringComparison.Ordinal);
            Click(save);
            await UiTestHost.WaitForAsync(() => notice.Text!.StartsWith("Could not share", StringComparison.Ordinal));
            Assert.Equal(exported, await File.ReadAllTextAsync(csv, token));
            Assert.Same(origin, runspace.InspectorSheetSelection);

            var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.Next = pending.Task;
            Click(save);
            await UiTestHost.WaitForAsync(() => picker.Requests == 3);
            Assert.Same(review, picker.Dialog);
            runspace.InspectorSearchText = "unrelated";
            runspace.InspectorSearchText = "share";
            var stale = Path.Combine(folder.FullName, "stale.csv");
            pending.SetResult(stale);
            await UiTestHost.WaitForAsync(() => !review.IsShareOperationRunning && notice.Text!.StartsWith("Properties changed", StringComparison.Ordinal));
            Assert.False(File.Exists(stale));
            review.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !review.IsVisible);
            Assert.False(File.Exists(stale));
            Assert.Same(target, runspace.SelectedInspectorTarget);
            Assert.Same(snapshot, runspace.CurrentInspectorSnapshot);
            Assert.Equal(delivery, runspace.LatestExecutionRequestId);
            Assert.Equal(transcript, runspace.ConsoleTranscript);
            Assert.Equal("share", runspace.InspectorSearchText);
            Assert.Equal(getterReads, session.NativeRunspace.SessionStateProxy.GetVariable("sheetShareReads"));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void Click(Control control)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(center, MouseButton.Left);
        root.MouseUp(center, MouseButton.Left);
    }

    private sealed class Picker : IWorkspacePathPicker
    {
        public Task<string?> Next { get; set; } = Task.FromResult<string?>(null);
        public Window? Dialog { get; private set; }
        public int Requests { get; private set; }

        public Task<string?> PickInspectorSheetPathAsync(Window owner)
        {
            Dialog = owner;
            Requests++;
            return Next;
        }

        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
    }
}
