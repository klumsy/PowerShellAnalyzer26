using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyHtmlPreviewAsync(MainWindow window, MainWindowViewModel vm, RunspaceTabViewModel first, bool expectNative)
    {
        Stage("Render a styled report through Out-PSAHtml");
        await ShowReportAsync(first, "North relay", 42);
        await ShowReportAsync(first, "North relay", 43);
        await CaptureAsync(window, "html-report.png");
        if (expectNative && OperatingSystem.IsLinux())
        {
            // Give an external X11 recorder time to capture the native child without switching tabs.
            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        Stage("Switch runspaces and restore each preview");
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => vm.SelectedRunspace is not null && !ReferenceEquals(vm.SelectedRunspace, first));
        var second = vm.SelectedRunspace!;
        await ShowReportAsync(second, "East relay", 17);
        vm.SelectedRunspace = first;
        Require(first.SelectedWorkspaceTab == RunspaceWorkspaceTab.Html, "The first runspace lost its selected HTML tab.");
        await RequireReportAsync(first, "North relay", 43);
        vm.SelectedRunspace = second;
        await RequireReportAsync(second, "East relay", 17);

        Stage("Render streamed ConvertTo-Html without pulling in adjacent output");
        await SubmitHtmlAsync(second,
            "[pscustomobject]@{ Station = 'West relay'; Reading = 58 } | ConvertTo-Html; 'outside report'", "West relay");
        await RequireTableAsync("West relay", 58);
        Require(!second.HtmlDocumentContent.Contains("outside report", StringComparison.Ordinal), "Non-HTML output leaked into the report.");
        if (expectNative && OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("PSA_SMOKE_PRIVATE_WINDOWS") == "1")
        {
            Stage("Copy the exact current HTML document through the Windows clipboard");
            var clipboard = window.Clipboard!;
            await clipboard.SetTextAsync("No report copied");
            var copy = FindByName<Button>(window, "CopyHtmlSourceButton");
            await WaitUntilAsync(() => copy.IsEffectivelyVisible && copy.IsEffectivelyEnabled);
            Invoke(copy);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!string.Equals(await clipboard.TryGetTextAsync().WaitAsync(timeout.Token), second.HtmlDocumentContent, StringComparison.Ordinal))
                await Task.Delay(30, timeout.Token);
            _report["HtmlClipboard"] = "Matched the active runspace's complete streamed HTML, not the prior report or adjacent text";
        }
        await CaptureAsync(window, "html-streamed-table.png");
        _report["HtmlPreview"] = new { Native = expectNative, Updated = 43, SecondRunspace = 17, StreamedTable = "West relay|58" };

        async Task ShowReportAsync(RunspaceTabViewModel tab, string title, int reading)
        {
            var report = $$"""
                @'
                <!DOCTYPE html><html><head><meta charset="utf-8"><style>
                body { margin: 0; background: #10232d; color: #d5e6e4; font: 16px sans-serif; }
                main { margin: 24px auto; max-width: 720px; padding: 0 24px; }
                h1 { margin: 8px 0 6px; font: bold 44px Georgia, serif; color: #5eead4; }
                p { margin: 6px 0 18px; } .label { font-size: 13px; letter-spacing: 0.12em; color: #a8c8c4; }
                table { width: 100%; border-collapse: collapse; background: #193846; }
                th,td { text-align: left; padding: 9px 16px; } th { background: #255464; }
                </style></head><body><main>
                <p class="label">NETWORK TELEMETRY / LIVE RUNSPACE</p>
                <h1 id="psa-native-reading">{{title}}</h1>
                <p>Latest station readings from the PowerShell pipeline.</p>
                <table><tr><th>Station</th><th>Reading</th></tr><tr><td>{{title}}</td><td>{{reading}}</td></tr></table>
                </main></body></html>
                '@ | Out-PSAHtml
                """;
            await SubmitHtmlAsync(tab, report, $"<td>{reading}</td>");
            await RequireReportAsync(tab, title, reading);
        }

        async Task SubmitHtmlAsync(RunspaceTabViewModel tab, string command, string marker)
        {
            await WaitUntilAsync(() => FindById<Button>(window, "PsaConsoleRun").IsEffectivelyEnabled);
            Peer<IValueProvider>(FindById<TextBox>(window, "PsaConsoleInput")).SetValue(command);
            Peer<IInvokeProvider>(FindById<Button>(window, "PsaConsoleRun")).Invoke();
            await WaitUntilAsync(() => !tab.IsBusy && tab.HtmlDocumentContent.Contains(marker, StringComparison.Ordinal), () => tab.StatusText);
            tab.SelectedWorkspaceTab = RunspaceWorkspaceTab.Html;
        }

        async Task RequireReportAsync(RunspaceTabViewModel tab, string title, int reading)
        {
            Require(tab.HtmlDocumentContent.Contains(title, StringComparison.Ordinal), "The runspace published the wrong report.");
            if (expectNative)
                await AssertRenderedHtmlAsync(window, $"{title}|rgb(94, 234, 212)",
                    "(() => { const h = document.getElementById('psa-native-reading'); return h ? h.textContent + '|' + getComputedStyle(h).color : ''; })()");
            else
                await WaitUntilAsync(() => HasStructuredText(title));
            await RequireTableAsync(title, reading);
        }

        async Task RequireTableAsync(string title, int reading)
        {
            if (expectNative)
                await AssertRenderedHtmlAsync(window, $"{title}|{reading}",
                    "Array.from(document.querySelectorAll('table tr:last-child td')).map(cell => cell.textContent).join('|')");
            else
                await WaitUntilAsync(() => window.GetVisualDescendants().OfType<InlineHtmlTable>().Any(table => table.IsEffectivelyVisible &&
                    table.Bounds.Height > 0 && ContainsText(table, title) && ContainsText(table, reading.ToString())));
        }

        bool HasStructuredText(string text) => window.GetVisualDescendants().OfType<TabControl>()
            .Any(tab => tab.Name == "InlineHtmlFallback" && tab.IsEffectivelyVisible && tab.SelectedIndex == 0 && ContainsText(tab, text));

        static bool ContainsText(Control parent, string text) => parent.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => block.IsEffectivelyVisible && block.Text == text);
    }
}
