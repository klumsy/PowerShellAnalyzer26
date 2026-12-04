using System.Xml;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed partial class XmlOutlineUiTests
{
    [AvaloniaFact]
    public async Task CopiesAnXPathSelectionAndSavesItAsAStandaloneElement()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var path = Path.Combine(files.Root, "relay.xml");
        var picker = new XmlPicker { Next = Task.FromResult<string?>(path) };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 800;
        window.Height = 720;
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Xml;
        await RunAsync(vm, runspace, """
            [xml]'<fleet xmlns:r="urn:relay"><r:relay id="first" state="ready"/><r:relay id="second" state="ready"><port>9443</port></r:relay></fleet>'
            """);
        await UiTestHost.WaitForAsync(() => runspace.XmlPreview is { Elements.Count: 4 });
        var preview = runspace.XmlPreview!;
        var revision = runspace.LatestExecutionRequestId;
        var outline = UiTestHost.FindRequiredDescendant<Button>(window, "XmlOutlineButton");
        Click(window, outline);
        var flyout = Assert.IsType<Flyout>(outline.Flyout);
        var pane = Assert.IsAssignableFrom<Control>(flyout.Content);
        var xpath = pane.FindControl<ToggleButton>("XmlXPathMode")!;
        var input = pane.FindControl<TextBox>("XmlOutlineQuery")!;
        var list = pane.FindControl<ListBox>("XmlOutlineList")!;
        var copy = pane.FindControl<Button>("XmlCopyElement")!;
        var save = pane.FindControl<Button>("XmlSaveElement")!;
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && xpath.Bounds.Width > 0 && input.IsFocused);
        var popup = TopLevel.GetTopLevel(input)!;
        Click(popup, xpath);
        Assert.False(copy.IsEnabled);
        input.Text = "//r:relay[@state='ready']";
        popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => list.ItemCount == 2 && copy.IsEnabled && save.IsEnabled);
        popup.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Assert.Equal("second", Assert.IsType<XmlElementSpan>(list.SelectedItem).Key);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(popup, "xml-export-selected-element.png", shell.ContentRoot)));

        Click(popup, copy);
        await UiTestHost.WaitForAsync(() => vm.StatusText.StartsWith("Copied <r:relay>", StringComparison.Ordinal));
        var clipboard = Assert.IsType<string>(await window.Clipboard!.TryGetTextAsync());
        AssertStandaloneSecond(clipboard);
        Assert.True(flyout.IsOpen);
        Click(popup, save);
        await UiTestHost.WaitForAsync(() => vm.StatusText == "Saved relay.xml.");
        Assert.False(flyout.IsOpen);
        Assert.True(picker.Element);
        AssertStandaloneSecond(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Same(preview, runspace.XmlPreview);
        Assert.Equal(revision, runspace.LatestExecutionRequestId);
    }

    [AvaloniaFact]
    public async Task SavesTheCapturedDocumentWithoutOverwritingAndRetiresThePickerOnPreviewChange()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var path = Path.Combine(files.Root, "survey.xml");
        var picker = new XmlPicker { Next = Task.FromResult<string?>(path) };
        await using var shell = await UiTestHost.LaunchMainWindowAsync(workspacePicker: picker);
        var (window, vm) = (shell.Window, shell.ViewModel);
        var runspace = vm.SelectedRunspace!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Xml;
        await RunAsync(vm, runspace, """
            [xml]'<?xml version="1.0" encoding="iso-8859-1"?><survey>Qu&#233;bec</survey>'
            """);
        await UiTestHost.WaitForAsync(() => runspace.XmlPreview is { Elements.Count: 1 });
        var preview = runspace.XmlPreview!;
        var button = UiTestHost.FindRequiredDescendant<Button>(window, "XmlExportButton");
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        Click(window, button);
        await UiTestHost.WaitForAsync(() => menu.IsOpen);
        var save = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Save XML..."));
        Assert.True(save.IsEnabled);
        save.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => vm.StatusText == "Saved survey.xml.");
        menu.Hide();
        Assert.False(picker.Element);
        var exported = new XmlDocument();
        exported.Load(path);
        Assert.Equal("Qu\u00e9bec", exported.DocumentElement!.InnerText);
        Assert.Equal("utf-8", Assert.IsType<XmlDeclaration>(exported.FirstChild).Encoding);

        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(path, "do not overwrite", token);
        await window.TransferCapturedXmlAsync(runspace, preview, element: null, save: true);
        Assert.StartsWith("Could not save XML.", vm.StatusText);
        Assert.Equal("do not overwrite", await File.ReadAllTextAsync(path, token));

        var calls = picker.Calls;
        var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.Next = reply.Task;
        var pending = window.TransferCapturedXmlAsync(runspace, preview, element: null, save: true);
        await UiTestHost.WaitForAsync(() => picker.Calls > calls);
        await RunAsync(vm, runspace, "[xml]'<replacement/>'");
        await UiTestHost.WaitForAsync(() => runspace.XmlPreview?.Text.Contains("replacement", StringComparison.Ordinal) == true);
        var stale = Path.Combine(files.Root, "stale.xml");
        reply.SetResult(stale);
        await pending;
        Assert.False(File.Exists(stale));

        await RunAsync(vm, runspace, "'<uncLOSED>'");
        await UiTestHost.WaitForAsync(() => runspace.XmlPreview is { IsWellFormed: false, Text: "<uncLOSED>" });
        Click(window, button);
        await UiTestHost.WaitForAsync(() => menu.IsOpen);
        Assert.False(save.IsEnabled);
        var copy = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Source"));
        copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => vm.StatusText == "Copied XML source.");
        Assert.Equal("<uncLOSED>", await window.Clipboard!.TryGetTextAsync());
        menu.Hide();
    }

    private static void AssertStandaloneSecond(string xml)
    {
        var document = new XmlDocument();
        document.LoadXml(xml);
        Assert.Equal("urn:relay", document.DocumentElement!.NamespaceURI);
        Assert.Equal("second", document.DocumentElement.GetAttribute("id"));
        Assert.Equal("9443", document.DocumentElement.InnerText);
        Assert.DoesNotContain("first", xml);
    }

    private sealed class XmlPicker : IWorkspacePathPicker
    {
        public Task<string?> Next { get; set; } = Task.FromResult<string?>(null);
        public bool Element { get; private set; }
        public int Calls { get; private set; }
        public Task<string?> PickFolderAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickFileAsync(Window owner) => Task.FromResult<string?>(null);
        public Task<string?> PickSavePathAsync(Window owner, string suggestedName) => Task.FromResult<string?>(null);
        public Task<string?> PickXmlExportPathAsync(Window owner, bool element)
        {
            Calls++;
            Element = element;
            return Next;
        }
    }
}
