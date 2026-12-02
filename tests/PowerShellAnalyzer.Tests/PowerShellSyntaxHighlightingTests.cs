using Avalonia.Headless.XUnit;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.Tests;

public sealed class PowerShellSyntaxHighlightingTests
{
    [AvaloniaFact]
    public void NestedExpressionsHaveCodeColorsAndReturnToTheEnclosingString()
    {
        const string text = """
            #region @1 Relay report
            $report = "Reading $(if ($true) { [Math]::Max(17.5, [Math]::Min(23, 29)) }) finished"
            $nested = "Outer $("Inner $($station.Name)") end"
            $variables = "${station label} at $env:COMPUTERNAME, ready: $true"
            Write-Output $report
            #endregion
            """;
        var source = Prepare(text);
        Has(0, "#region @1 Relay report", "Region");
        Has(1, "Reading ", "String");
        Has(1, "$(", "Operator");
        Has(1, "if", "Keyword");
        Has(1, "$true", "Boolean");
        Has(1, "17.5", "Number");
        Has(1, "23", "Number");
        Has(1, " finished", "String");
        Has(2, "Inner ", "String");
        Has(2, "$station", "Variable");
        Has(2, " end", "String");
        Has(3, "${station label}", "Variable");
        Has(3, "$env:COMPUTERNAME", "Variable");
        Has(3, "$true", "Boolean");
        Has(4, "Write-Output", "Command");
        Has(5, "#endregion", "Region");

        void Has(int line, string fragment, string style) => Assert.Contains(source.Lines[line].Runs,
            run => run.Text.Contains(fragment, StringComparison.Ordinal) && Style(run) == style);
    }

    [AvaloniaFact]
    public void HereStringsLiteralQuotesEscapesAndCommentsDoNotChangeTheFollowingCode()
    {
        const string text = """
            $quoted = 'It''s $($real); literal'
            $literal = @'
            No interpolation: $($real)
            '@
            $report = @"
            A quoted word "hello"; escaped `$(1 + 2) and `$ignored; partial `$($stillLive)
            Value: $(
                <# Ignore ) and $unused #>
                'text with )'
                Get-Date # unmatched ) stays a comment
            ) finish
            "@
            $ready = "Begin ""quoted"" $(Get-Item) end"
            Write-Output $ready
            """;
        var source = Prepare(text);
        Has(0, "It''s $($real); literal", "String");
        Has(2, "$($real)", "String");
        Has(5, "`$(1 + 2) and `$ignored; partial `$(", "String");
        Has(5, "$stillLive", "Variable");
        Has(7, "<# Ignore ) and $unused #>", "Comment");
        Has(8, "'text with )'", "String");
        Has(9, "Get-Date", "Command");
        Has(9, "# unmatched ) stays a comment", "Comment");
        Has(10, " finish", "String");
        Has(12, "Begin \"\"quoted\"\" ", "String");
        Has(12, "Get-Item", "Command");
        Has(13, "$ready", "Variable");

        void Has(int line, string fragment, string style) => Assert.Contains(source.Lines[line].Runs,
            run => run.Text.Contains(fragment, StringComparison.Ordinal) && Style(run) == style);
    }

    [AvaloniaFact]
    public void PublishingASelectionCarriesTheStartingHereStringAndExpressionState()
    {
        const string text = """
            $report = @"
            Report: $(
                Get-Date
                [Math]::Max(2, 4)
            ) tail
            "@
            """;
        var start = text.IndexOf("Get-Date", StringComparison.Ordinal);
        var end = text.IndexOf(" tail", StringComparison.Ordinal) + " tail".Length;
        var source = SourcePublisher.Prepare(new("Relay.ps1", text, true, start, end - start), TestContext.Current.CancellationToken);
        Assert.Equal(text[start..end], source.Text);
        Assert.Equal("Command", Style(Assert.Single(source.Lines[0].Runs)));
        Assert.Contains(source.Lines[1].Runs, run => run.Text.Contains("::Max(", StringComparison.Ordinal) && Style(run) == "Code");
        Assert.Equal((" tail", "String"), (source.Lines[2].Runs[^1].Text, Style(source.Lines[2].Runs[^1])));
    }

    [AvaloniaFact]
    public async Task EditorShowsCodeInsideAnExpandableReportWithoutRunningIt()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 690;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window, "Editor");
        editor.Text = """
            #region @1 Relay status
            $station = 'North quay'
            $report = @"
            Station: $station
            Peak: $([Math]::Max(17.5, 18.25))
            Label: $(('Arrival ' + $station).ToUpperInvariant())
            Literal: `$([Math]::Max(1, 2))
            "@
            $report | Write-Output
            #endregion
            """;
        Assert.Same(PowerShellSyntaxHighlighting.GetDefinition(), editor.SyntaxHighlighting);
        var runspace = shell.ViewModel.SelectedRunspace!;
        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0 && editor.TextArea.TextView.VisualLinesValid &&
            editor.TextArea.TextView.VisualLines.Any(line => line.FirstDocumentLine.LineNumber == 9));
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-interpolation-highlighting.png", shell.ContentRoot)));
    }

    private static SourcePublication Prepare(string text) => SourcePublisher.Prepare(new("Relay.ps1", text, true),
        TestContext.Current.CancellationToken);

    private static string Style(SourcePublicationRun run) => SourcePublisher.Palette[run.Style].Name;
}
