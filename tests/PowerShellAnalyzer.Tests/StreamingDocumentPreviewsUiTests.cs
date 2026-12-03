using System.Collections.Concurrent;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class StreamingDocumentPreviewsUiTests
{
    [AvaloniaTheory]
    [InlineData("")]
    [InlineData(" -NoTypeInformation")]
    public async Task StockStreamingXmlPublishesOneIndexedDocumentAcrossDeliveryBatches(string option)
    {
        var probe = new RenderProbe("do not block this document");
        using var barrier = new PipelineTestBarrier();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IXmlPresentationService>(new GatedXml(probe)));
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await SubmitAsync(vm, runspace, "[xml]'<previous>Retained XML</previous>'");
        await UiTestHost.WaitForAsync(() => runspace.XmlPreview?.IsWellFormed == true);
        var previous = runspace.XmlPreview;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Xml;
        runspace.CommandText = $$"""
            '<h2>Independent HTML</h2>' | Out-PSAhtml
            & {
                [pscustomobject]@{ Station = 'Harbor <North>'; Reading = 42 }
                {{barrier.WaitScript}}
                [pscustomobject]@{ Station = 'Pier'; Reading = 53 }
            } | ConvertTo-Xml -As Stream -Depth 2{{option}}
            'console tail'
            """;
        try
        {
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => barrier.IsReached && runspace.IsBusy &&
                runspace.ResultRows.OfType<string>().Any(text => text.Contains("Harbor &lt;North&gt;", StringComparison.Ordinal)));
            Assert.DoesNotContain("</Objects>", runspace.ResultRows.OfType<string>());
            Assert.Same(previous, runspace.XmlPreview);
            Assert.Single(probe.Rendered);
            barrier.Release();
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.XmlPreview is { IsWellFormed: true } preview &&
                !ReferenceEquals(preview, previous) && preview.Text.Contains("Pier", StringComparison.Ordinal));

            var result = Assert.IsType<XmlPresentationResult>(runspace.XmlPreview);
            Assert.Equal(2, result.Elements.Count(element => element.Name == "Object"));
            var stations = XmlElementQuery.Find(result, "//Property[@Name='Station']", TestContext.Current.CancellationToken);
            Assert.Null(stations.Error);
            Assert.Equal(2, stations.Matches.Count);
            Assert.StartsWith("""<?xml version="1.0" encoding="utf-8"?>""", result.Text, StringComparison.Ordinal);
            Assert.Contains("Harbor &lt;North&gt;", result.Text);
            Assert.Contains("</Objects>", result.Text);
            Assert.Contains("Independent HTML", runspace.HtmlDocumentContent);
            Assert.DoesNotContain("console tail", result.Text);
            Assert.Contains("console tail", runspace.ConsoleTranscript);
            Assert.Equal("<Objects>", Assert.Single(runspace.ResultRows.OfType<string>(), value => value.StartsWith("<Objects>", StringComparison.Ordinal)));
            Assert.Equal("console tail", runspace.ResultRows.Last());
            Assert.Equal(2, probe.Rendered.Count);
            Assert.Equal(0, probe.UiThreadCalls);
            if (option.Length == 0)
            {
                var window = shell.Window;
                var outline = UiTestHost.FindRequiredDescendant<Button>(window, "XmlOutlineButton");
                var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "XmlEditor");
                await UiTestHost.WaitForAsync(() => editor.Text == result.Text && outline.IsEnabled);
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "streamed-xml-preview.png", shell.ContentRoot)));
                var flyout = Assert.IsType<Flyout>(outline.Flyout);
                flyout.ShowAt(outline);
                var pane = Assert.IsAssignableFrom<Control>(flyout.Content);
                var mode = pane.FindControl<ToggleButton>("XmlXPathMode")!;
                var query = pane.FindControl<TextBox>("XmlOutlineQuery")!;
                var list = pane.FindControl<ListBox>("XmlOutlineList")!;
                await UiTestHost.WaitForAsync(() => flyout.IsOpen && mode.IsEnabled && mode.Bounds.Width > 0);
                var popup = TopLevel.GetTopLevel(pane)!;
                var point = mode.TranslatePoint(new Point(mode.Bounds.Width / 2, mode.Bounds.Height / 2), popup)!.Value;
                popup.MouseDown(point, MouseButton.Left);
                popup.MouseUp(point, MouseButton.Left);
                await UiTestHost.WaitForAsync(() => mode.IsChecked == true && query.IsFocused);
                query.Text = "//Property[@Name='Station']";
                popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await UiTestHost.WaitForAsync(() => list.ItemCount == 2);
                popup.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                var station = Assert.IsType<XmlElementSpan>(list.SelectedItem);
                Assert.Equal(stations.Matches[1], station);
                popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await UiTestHost.WaitForAsync(() => !flyout.IsOpen && editor.SelectedText == "<Property");
                Assert.Equal(station.Line, editor.TextArea.Caret.Line);
            }
        }
        finally { if (!barrier.IsReleased) barrier.Release(); }
    }

    [AvaloniaFact]
    public async Task StoppingBetweenXmlRecordsLeavesThePreviousPreviewAndRetiresTheEnvelope()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await SubmitAsync(vm, runspace, "[xml]'<previous>Completed report</previous>'");
        await UiTestHost.WaitForAsync(() => runspace.XmlPreview?.IsWellFormed == true);
        var previous = runspace.XmlPreview;
        runspace.CommandText = """
            & {
                [pscustomobject]@{ Station = 'Unfinished packet' }
                $null = Read-Host 'Hold the XML pipeline'
                [pscustomobject]@{ Station = 'Never finishes' }
            } | ConvertTo-Xml -As Stream
            """;
        try
        {
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.PendingHostPrompt is not null &&
                runspace.ResultRows.OfType<string>().Any(text => text.Contains("Unfinished packet", StringComparison.Ordinal)));
            await vm.StopCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.XmlStatusText.StartsWith("Incomplete streamed XML", StringComparison.Ordinal));
            Assert.Same(previous, runspace.XmlPreview);
            Assert.DoesNotContain("</Objects>", runspace.ResultRows.OfType<string>());

            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var peer = vm.SelectedRunspace!;
            await SubmitAsync(vm, peer, "59 | ConvertTo-Xml -As Stream");
            await UiTestHost.WaitForAsync(() => peer.XmlPreview is { IsWellFormed: true } p && p.Text.Contains(">59<", StringComparison.Ordinal));
            Assert.Same(previous, runspace.XmlPreview);

            vm.SelectedRunspace = runspace;
            await SubmitAsync(vm, runspace, "'</Objects>'");
            await UiTestHost.WaitForAsync(() => runspace.XmlText == "</Objects>");
            Assert.False(runspace.XmlPreview!.IsWellFormed);
            await SubmitAsync(vm, runspace, "71 | ConvertTo-Xml -As Stream");
            await UiTestHost.WaitForAsync(() => runspace.XmlPreview is { IsWellFormed: true } p && p.Text.Contains(">71<", StringComparison.Ordinal));
            Assert.DoesNotContain("Unfinished packet", runspace.XmlText);
            Assert.Contains(">59<", peer.XmlText);
        }
        finally { if (runspace.IsBusy) await vm.StopCommand.ExecuteAsync(null); }
    }

    [AvaloniaTheory]
    [InlineData("")]
    [InlineData(" -Fragment")]
    public async Task StockStreamingHtmlAssemblesTheTableAndKeepsOtherResults(string format)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await SubmitAsync(vm, runspace, $$"""
            'before markup'
            [pscustomobject]@{ Station = 'Harbor relay'; Reading = 42 } | ConvertTo-Html{{format}}
            '<fleet><table>XML detail stays in the XML tab</table></fleet>'
            'after markup'
            """);
        await UiTestHost.WaitForAsync(() => runspace.HtmlDocumentContent.Contains("Harbor relay", StringComparison.Ordinal) &&
            runspace.XmlText.Contains("XML detail stays", StringComparison.Ordinal));

        Assert.Contains("<table>", runspace.HtmlDocumentContent);
        Assert.Contains("</table>", runspace.HtmlDocumentContent);
        Assert.Contains("<td>42</td>", runspace.HtmlDocumentContent);
        Assert.DoesNotContain("after markup", runspace.HtmlDocumentContent);
        Assert.DoesNotContain("XML detail", runspace.HtmlDocumentContent);
        Assert.Contains("  <table>XML detail", runspace.XmlText);
        Assert.Equal("before markup", runspace.ResultRows.First());
        Assert.Equal("after markup", runspace.ResultRows.Last());
        Assert.Contains(runspace.ResultRows, item => item is string text && text.StartsWith("<tr><td>Harbor relay"));
        var table = Assert.Single(runspace.HtmlBlocks.OfType<HtmlTableBlockViewModel>());
        Assert.Equal(new[] { "Station", "Reading" }, table.Headers);
        Assert.Equal(new[] { "Harbor relay", "42" }, Assert.Single(table.Rows).Cells);

        if (format.Length == 0)
        {
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Html;
            var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(shell.Window);
            Assert.NotNull(workspace.FindControl<ContentControl>("HtmlPaneHost"));
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "streamed-html-report.png", shell.ContentRoot)));
        }
    }

    [AvaloniaFact]
    public async Task HtmlPreviewCoalescesABurstWithoutHoldingUpConsoleOrResults()
    {
        var probe = new RenderProbe("hold first page");
        using var barrier = new PipelineTestBarrier();
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IHtmlPresentationService>(new GatedHtml(probe)));
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        runspace.CommandText = $$"""
            '<p>hold first page</p>' | Out-PSAhtml
            {{barrier.WaitScript}}
            for ($i=1; $i -le 200; $i++) { "<p>checkpoint $i</p>" }
            'plain tail stays in the console'
            """;
        try
        {
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => barrier.IsReached && probe.Started.Task.IsCompleted && runspace.ResultRows.Count == 1);
            barrier.Release();
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 202);
            Assert.Contains("plain tail stays in the console", runspace.ConsoleTranscript);
            Assert.Single(probe.Rendered);
            probe.Release.TrySetResult();
            await UiTestHost.WaitForAsync(() => runspace.HtmlDocumentContent.Contains("checkpoint 200", StringComparison.Ordinal));
            Assert.Equal(2, probe.Rendered.Count);
            Assert.DoesNotContain("hold first page", runspace.HtmlDocumentContent);
            Assert.Equal(0, probe.UiThreadCalls);
        }
        finally
        {
            if (!barrier.IsReleased) barrier.Release();
            probe.Release.TrySetResult();
        }
    }

    [AvaloniaFact]
    public async Task APreviousHtmlRenderCannotPublishInTheNextExecutionOrReplaceAnotherRunspace()
    {
        var probe = new RenderProbe("retired page");
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IHtmlPresentationService>(new GatedHtml(probe)));
        var vm = shell.ViewModel;
        var first = Assert.Single(vm.Runspaces);
        try
        {
            await SubmitAsync(vm, first, "'<h2>retired page</h2>' | Out-PSAhtml");
            await UiTestHost.WaitForAsync(() => probe.Started.Task.IsCompleted);
            await SubmitAsync(vm, first, "'<h2>current page</h2>' | Out-PSAhtml; 'not markup'");
            var publications = new List<string>();
            first.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(first.HtmlDocumentContent)) publications.Add(first.HtmlDocumentContent);
            };
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var second = vm.SelectedRunspace!;
            await SubmitAsync(vm, second, "'<h2>other runspace page</h2>' | Out-PSAhtml");
            await UiTestHost.WaitForAsync(() => second.HtmlDocumentContent.Contains("other runspace page", StringComparison.Ordinal));

            probe.Release.TrySetResult();
            await UiTestHost.WaitForAsync(() => first.HtmlDocumentContent.Contains("current page", StringComparison.Ordinal));
            Assert.NotEmpty(publications);
            Assert.DoesNotContain(publications, page => page.Contains("retired page", StringComparison.Ordinal));
            Assert.Contains("other runspace page", second.HtmlDocumentContent);
            Assert.Same(second, vm.SelectedRunspace);
        }
        finally { probe.Release.TrySetResult(); }
    }

    [AvaloniaFact]
    public async Task StopAndANewRunStayResponsiveWhileAnXmlPreviewIsBlocked()
    {
        var probe = new RenderProbe("retired XML");
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IXmlPresentationService>(new GatedXml(probe)));
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        try
        {
            runspace.CommandText = "[xml]'<report>retired XML</report>'; $null = Read-Host 'Hold pipeline'";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => probe.Started.Task.IsCompleted && runspace.PendingHostPrompt is not null && runspace.IsBusy);
            Assert.NotEmpty(runspace.ResultRows);
            await vm.StopCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.Contains("stopped", runspace.StatusText, StringComparison.OrdinalIgnoreCase);

            await SubmitAsync(vm, runspace, "[xml]'<report><sample>53</sample></report>'; 'new output is independent of XML formatting'");
            Assert.Equal(2, runspace.ResultRows.Count);
            var updates = new List<string>();
            runspace.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(runspace.XmlText)) updates.Add(runspace.XmlText);
            };
            probe.Release.TrySetResult();
            await UiTestHost.WaitForAsync(() => runspace.XmlText.Contains("  <sample>53</sample>", StringComparison.Ordinal));
            Assert.All(updates, xml => Assert.DoesNotContain("retired XML", xml));
            Assert.Equal(2, probe.Rendered.Count);
            Assert.Equal(0, probe.UiThreadCalls);
        }
        finally
        {
            probe.Release.TrySetResult();
            if (runspace.IsBusy) await vm.StopCommand.ExecuteAsync(null);
        }
    }

    [AvaloniaFact]
    public async Task AStructuredFallbackFailureDoesNotDiscardTheNativeDocumentOrNextPreview()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync(configureServices: services =>
            services.AddSingleton<IHtmlPresentationService>(new GatedHtml(new RenderProbe("never blocked"), failStructured: true)));
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        await SubmitAsync(vm, runspace, "'<h1>structured fallback failed</h1>' | Out-PSAhtml");
        await UiTestHost.WaitForAsync(() => runspace.HtmlDocumentContent.Contains("<h1>structured fallback failed</h1>", StringComparison.Ordinal));
        Assert.Contains("Structured preview unavailable", Assert.IsType<HtmlParagraphBlockViewModel>(Assert.Single(runspace.HtmlBlocks)).Text);
        await SubmitAsync(vm, runspace, "'<!DOCTYPE html><h1>next report renders</h1>' | Out-PSAhtml");
        await UiTestHost.WaitForAsync(() => runspace.HtmlDocumentContent.Contains("<h1>next report renders</h1>", StringComparison.Ordinal));
        Assert.Contains(runspace.HtmlBlocks.OfType<HtmlHeadingBlockViewModel>(), heading => heading.Text == "next report renders");
    }

    private static async Task SubmitAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace, string command)
    {
        runspace.CommandText = command;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.LastExecutionScriptText == command);
    }

    private sealed class RenderProbe(string blockedText)
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string> Rendered { get; } = new();
        public int UiThreadCalls;

        public void Observe(string text)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Interlocked.Increment(ref UiThreadCalls);
                throw new InvalidOperationException("The preview formatter must not run on the UI thread.");
            }
            Rendered.Enqueue(text);
            if (!text.Contains(blockedText, StringComparison.Ordinal)) return;
            Started.TrySetResult();
            Release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        }
    }

    private sealed class GatedHtml(RenderProbe probe, bool failStructured = false) : IHtmlPresentationService
    {
        private readonly HtmlPresentationService _inner = new();
        public string BuildDocument(string title, string content, HtmlContentKind kind)
        {
            probe.Observe(content);
            return _inner.BuildDocument(title, content, kind);
        }

        public Uri BuildDocumentUri(string title, string content, HtmlContentKind kind) =>
            throw new InvalidOperationException("Embedded preview does not require a data URI.");
        public HtmlRenderDocument BuildRenderDocument(string title, string content, HtmlContentKind kind) =>
            failStructured && content.Contains("structured fallback failed", StringComparison.Ordinal)
                ? throw new InvalidOperationException("Structured parser failure.")
                : _inner.BuildRenderDocument(title, content, kind);
        public bool LooksLikeHtml(string text) => _inner.LooksLikeHtml(text);
        public bool LooksLikeHtmlDocument(string text) => _inner.LooksLikeHtmlDocument(text);
    }

    private sealed class GatedXml(RenderProbe probe) : IXmlPresentationService
    {
        private readonly XmlPresentationService _inner = new();
        public XmlPresentationResult Format(XmlDocument document)
        {
            probe.Observe(document.OuterXml);
            return _inner.Format(document);
        }
        public XmlPresentationResult Format(string xmlText)
        {
            probe.Observe(xmlText);
            return _inner.Format(xmlText);
        }
        public bool LooksLikeXml(string value) => _inner.LooksLikeXml(value);
    }
}
