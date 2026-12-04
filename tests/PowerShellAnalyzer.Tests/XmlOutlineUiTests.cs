using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class XmlOutlineUiTests
{
    [AvaloniaFact]
    public async Task XPathQueriesCapturedXmlAndJumpsToTheExactRepeatedNode()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        window.Width = 1100;
        window.Height = 780;
        var runspace = Assert.Single(vm.Runspaces);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Xml;
        await RunAsync(vm, runspace, """
            [xml] @'
            <fleet xmlns:r="urn:relay">
              <r:relay id="harbor" state="standby"><port>5000</port></r:relay>
              <r:relay id="beacon" state="ready"><port>5443</port></r:relay>
              <r:relay id="pier" state="ready"><port>9443</port></r:relay>
            </fleet>
            '@
            """);
        await UiTestHost.WaitForAsync(() => runspace.XmlPreview?.Elements.Count == 7);
        var before = runspace.ConsoleTranscript;
        var revision = runspace.LatestExecutionRequestId;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "XmlEditor");
        var outline = UiTestHost.FindRequiredDescendant<Button>(window, "XmlOutlineButton");
        Click(window, UiTestHost.FindRequiredDescendant<Button>(window, "XmlCollapseAll"));
        Click(window, outline);
        var flyout = Assert.IsType<Flyout>(outline.Flyout);
        var pane = Assert.IsAssignableFrom<Control>(flyout.Content);
        var input = pane.FindControl<TextBox>("XmlOutlineQuery")!;
        var xpath = pane.FindControl<ToggleButton>("XmlXPathMode")!;
        var list = pane.FindControl<ListBox>("XmlOutlineList")!;
        var status = pane.FindControl<TextBlock>("XmlOutlineStatus")!;
        var go = pane.FindControl<Button>("XmlGo")!;
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && xpath.IsEnabled && xpath.Bounds.Width > 0);
        var popup = TopLevel.GetTopLevel(input)!;
        Click(popup, xpath);
        await UiTestHost.WaitForAsync(() => xpath.IsChecked == true && input.IsFocused);
        popup.KeyTextInput("//r:relay[@state='ready']");
        Assert.Equal(0, list.ItemCount);
        popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => status.Text == "2 XPath matches" && list.ItemCount == 2);
        Assert.Contains("r = urn:relay", pane.FindControl<TextBlock>("XmlXPathNamespaces")!.Text);
        Assert.Equal(new[] { "beacon", "pier" }, list.Items.Cast<XmlElementSpan>().Select(element => element.Key));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "xml-xpath-results.png", shell.ContentRoot)));

        input.Text = "count(//r:relay)";
        Assert.False(go.IsEnabled);
        Assert.Equal(0, list.ItemCount);
        popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => status.Text?.StartsWith("Use an element path", StringComparison.Ordinal) == true);
        input.Text = "//r:relay[@state='ready']";
        popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => list.ItemCount == 2 && go.IsEnabled);
        popup.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        var selected = Assert.IsType<XmlElementSpan>(list.SelectedItem);
        Assert.Equal("pier", selected.Key);
        popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && editor.SelectedText == "<r:relay");
        Assert.Equal(selected.Line, editor.TextArea.Caret.Line);
        Assert.Equal(before, runspace.ConsoleTranscript);
        Assert.Equal(revision, runspace.LatestExecutionRequestId);
    }

    [AvaloniaFact]
    public async Task PickerUnfoldsTheMatchingElementAndKeepsStateSeparatePerRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var window = shell.Window;
        var first = Assert.Single(vm.Runspaces);
        first.SelectedWorkspaceTab = RunspaceWorkspaceTab.Xml;
        await RunAsync(vm, first, """
            $manifest = [xml] @'
            <fleet xmlns:r="urn:relay" name="Coastal network">
              <region id="north">
                <r:relay id="harbor" status="online">
                  <port role="telemetry">5443</port>
                  <port role="monitoring">9443</port>
                </r:relay>
              </region>
              <region id="south">
                <r:relay id="dunes" status="standby">
                  <port role="telemetry">5443</port>
                </r:relay>
              </region>
            </fleet>
            '@
            $manifest
            """);
        await UiTestHost.WaitForAsync(() => first.XmlPreview?.Elements.Count == 8);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "XmlEditor");
        var outline = UiTestHost.FindRequiredDescendant<Button>(window, "XmlOutlineButton");
        var collapse = UiTestHost.FindRequiredDescendant<Button>(window, "XmlCollapseAll");
        var folds = Assert.IsAssignableFrom<FoldingManager>(editor.TextArea.TextView.GetService(typeof(FoldingManager)));
        Click(window, collapse);
        Assert.NotEmpty(folds.AllFoldings);
        Assert.All(folds.AllFoldings, fold => Assert.True(fold.IsFolded));

        Click(window, outline);
        var flyout = Assert.IsType<Flyout>(outline.Flyout);
        var pane = Assert.IsAssignableFrom<Control>(flyout.Content);
        var input = pane.FindControl<TextBox>("XmlOutlineQuery")!;
        var list = pane.FindControl<ListBox>("XmlOutlineList")!;
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && input.IsFocused);
        Assert.Equal(8, list.ItemCount);
        var popup = TopLevel.GetTopLevel(input)!;
        popup.KeyTextInput("harbor");
        await UiTestHost.WaitForAsync(() => list.ItemCount == 1);
        var selected = Assert.IsType<XmlElementSpan>(list.SelectedItem);
        Assert.Equal("/fleet/region/r:relay", selected.Path);
        await UiTestHost.CaptureAsync(window, "xml-elements-outline.png", shell.ContentRoot);
        popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && editor.SelectedText == "<r:relay");
        Assert.Equal(selected.Line, editor.TextArea.Caret.Line);
        Assert.All(folds.GetFoldingsContaining(selected.Start), fold => Assert.False(fold.IsFolded));
        var collapsed = folds.AllFoldings.Where(fold => fold.IsFolded).Select(fold => fold.StartOffset).ToArray();
        Assert.NotEmpty(collapsed);
        await UiTestHost.CaptureAsync(window, "xml-elements-jump.png", shell.ContentRoot);

        Click(window, outline);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var second = vm.SelectedRunspace!;
        second.SelectedWorkspaceTab = RunspaceWorkspaceTab.Xml;
        Assert.NotSame(first, second);
        Assert.False(flyout.IsOpen);
        await RunAsync(vm, second, """
            $peer = [xml]'<wrapper xmlns:r="urn:peer"><r:active id="peer"><r:port>7000</r:port></r:active><ignore/></wrapper>'
            $peer.SelectSingleNode('/*/*[1]')
            """);
        await UiTestHost.WaitForAsync(() => second.XmlPreview?.Elements.Count == 2 && editor.Text.Contains("urn:peer"));
        Assert.DoesNotContain("wrapper", editor.Text);
        Assert.DoesNotContain("ignore", editor.Text);
        Assert.DoesNotContain("harbor", editor.Text);

        vm.SelectedRunspace = first;
        Assert.Contains("harbor", editor.Text);
        Assert.Equal(selected.Line, editor.TextArea.Caret.Line);
        Assert.Equal(collapsed, folds.AllFoldings.Where(fold => fold.IsFolded).Select(fold => fold.StartOffset));
        await RunAsync(vm, first, "'<fleet><broken></fleet>'");
        await UiTestHost.WaitForAsync(() => editor.Text == "<fleet><broken></fleet>");
        Assert.False(outline.IsEnabled);
        Assert.Empty(folds.AllFoldings);
    }

    private static async Task RunAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace, string command)
    {
        runspace.CommandText = command;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.LastExecutionScriptText == command);
    }

    private static void Click(TopLevel root, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
    }
}
