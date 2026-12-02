using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed class PowerShellWorkspaceRuleAnalyzer : IWorkspaceRuleAnalyzer
{
    private const int MaxSources = 128;
    private const int MaxRows = 2_000;
    private const int MaxResponse = 12 * 1024 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    private const string Worker = """
        [Console]::InputEncoding = [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        $WarningPreference = 'SilentlyContinue'
        $VerbosePreference = 'SilentlyContinue'
        function Write-Response($status, $rows) {
            Microsoft.PowerShell.Utility\ConvertTo-Json -InputObject @{ Status = $status; Rows = @($rows) } -Depth 4 -Compress
        }
        try {
            $request = [Console]::In.ReadToEnd() | Microsoft.PowerShell.Utility\ConvertFrom-Json -NoEnumerate
            $module = Microsoft.PowerShell.Core\Get-Module -ListAvailable -Name PSScriptAnalyzer | Microsoft.PowerShell.Utility\Select-Object -First 1
            if (-not $module) { Write-Response Missing @(); exit }
            $null = Microsoft.PowerShell.Core\Import-Module -Name $module.Path -ErrorAction Stop
            $PSModuleAutoLoadingPreference = 'None'
            $rules = @(
                'PSAvoidAssignmentToAutomaticVariable', 'PSAvoidGlobalVars', 'PSAvoidTrailingWhitespace',
                'PSAvoidUsingCmdletAliases', 'PSAvoidUsingEmptyCatchBlock', 'PSAvoidUsingInvokeExpression',
                'PSAvoidUsingPlainTextForPassword', 'PSAvoidUsingWriteHost', 'PSReviewUnusedParameter',
                'PSUseApprovedVerbs', 'PSUseDeclaredVarsMoreThanAssignments', 'PSUseSingularNouns',
                'PSPossibleIncorrectComparisonWithNull'
            )
            $rows = [System.Collections.Generic.List[object]]::new()
            $checked = 0
            for ($i = 0; $i -lt $request.Count; $i++) {
                $result = PSScriptAnalyzer\Invoke-ScriptAnalyzer -ScriptDefinition $request[$i] -IncludeRule $rules
                $checked++
                foreach ($entry in $result) {
                    if (-not $entry.Extent -or $entry.Severity -eq 'ParseError') { continue }
                    if ($rows.Count -ge 2000) { Write-Response "Limit:$checked" $rows.ToArray(); exit }
                    $message = $entry.Message
                    if ($message.Length -gt 1024) { $message = $message.Substring(0, 1024) }
                    $suggestions = @($entry.SuggestedCorrections)
                    $suggestion = if ($suggestions.Count -eq 1 -and $null -ne $suggestions[0] -and
                        $suggestions[0].Text.Length -le 1024 -and $suggestions[0].Description.Length -le 256) {
                        $fix = $suggestions[0]
                        @{ StartLine = $fix.StartLineNumber; StartColumn = $fix.StartColumnNumber
                            EndLine = $fix.EndLineNumber; EndColumn = $fix.EndColumnNumber
                            Text = [string]$fix.Text; Description = [string]$fix.Description }
                    }
                    $rows.Add(@{ Index = $i; Rule = $entry.RuleName; Severity = [string]$entry.Severity; Fix = $suggestion
                        Message = $message; Start = $entry.Extent.StartOffset; End = $entry.Extent.EndOffset
                        Line = $entry.Extent.StartLineNumber; Column = $entry.Extent.StartColumnNumber })
                }
            }
            Write-Response "Checked:$checked" $rows.ToArray()
        } catch {
            Write-Response Failed @()
        }
        """;

    public Task<WorkspaceDiagnosticScan> AnalyzeAsync(WorkspaceSources sources, CancellationToken token) =>
        Task.Run(() => AnalyzeCoreAsync(sources, token), token);

    private static async Task<WorkspaceDiagnosticScan> AnalyzeCoreAsync(WorkspaceSources sources, CancellationToken token)
    {
        var input = new List<(WorkspaceSource Source, string Text)>();
        var skipped = 0;
        foreach (var source in sources.Entries.Take(MaxSources))
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(source.Text)) continue;
            if (PowerShellScriptParseService.CanParseGuardedEditorSource(source.Text))
                input.Add((source, source.Text));
            else if (SyntaxOnlyDependencyPreamble.ReadSyntaxOnly(source.Text, token) is { } proof)
            {
                input.Add((source, proof.Text));
            }
            else skipped++;
        }

        var limited = sources.LimitReached || sources.Entries.Count > MaxSources;
        if (input.Count == 0)
            return Unavailable("No eligible PowerShell sources to analyze.");

        if (FindPowerShellOnPath() is not { } pwsh)
            return Unavailable("Optional rule analysis requires a separate PowerShell (pwsh on PATH) and PSScriptAnalyzer. The embedded console and syntax checking still work.");
        var start = new ProcessStartInfo(pwsh)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8
        };
        start.Environment["POWERSHELL_TELEMETRY_OPTOUT"] = "1";
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
                     Convert.ToBase64String(Encoding.Unicode.GetBytes(Worker)) })
            start.ArgumentList.Add(arg);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(75));
        using var worker = new Process { StartInfo = start };
        try
        {
            if (!worker.Start()) return Unavailable("Could not start PowerShell for rule analysis.");
        }
        catch (Win32Exception)
        {
            return Unavailable("Optional rule analysis requires a separate PowerShell (pwsh on PATH) and PSScriptAnalyzer. The embedded console and syntax checking still work.");
        }

        var runToken = deadline.Token;
        try
        {
            var output = ReadOutputAsync(worker.StandardOutput, runToken);
            var errors = worker.StandardError.BaseStream.CopyToAsync(Stream.Null, runToken);
            // Pass only guarded source strings, never filenames or PowerShell expressions.
            await worker.StandardInput.WriteAsync(JsonSerializer.Serialize(input.Select(entry => entry.Text)).AsMemory(), runToken)
                .ConfigureAwait(false);
            worker.StandardInput.Close();
            var json = await output.ConfigureAwait(false);
            await worker.WaitForExitAsync(runToken).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            if (worker.ExitCode != 0 || JsonSerializer.Deserialize<Reply>(json) is not { } reply)
                return Unavailable("PowerShell did not return a rule analysis report.");
            if (reply.Status == "Missing")
                return Unavailable("Install PSScriptAnalyzer in the PowerShell used by this app, then try again.");
            if (reply.Status is null || reply.Rows is null || reply.Rows.Length > MaxRows ||
                reply.Status.Split(':') is not [var status, var number] || status is not ("Checked" or "Limit") ||
                !int.TryParse(number, out var count) || count < 0 || count > input.Count)
                return Unavailable("PSScriptAnalyzer could not check these sources. Verify that the installed module loads in pwsh.");

            var reports = reply.Rows.Where(row => (uint)row.Index < (uint)count).GroupBy(row => row.Index)
                .OrderBy(group => group.Key).Select(group =>
                {
                    var (source, analyzed) = input[group.Key];
                    var lines = group.Any(row => row.Fix is not null) ? GetLines(source.Text) : [];
                    var issues = group.Select(row => ProjectRow(source.Text, analyzed, lines, row)).OfType<ParseIssue>()
                        .OrderBy(issue => issue.StartOffset).ToArray();
                    return new WorkspaceDiagnosticReport(source, new ScriptParseResult(issues, [], false));
                }).Where(report => report.Parse.Issues.Count > 0).ToArray();
            return new(reports, count, skipped, sources.SkippedSources, limited || status == "Limit")
                { SyntaxOnlySources = input.Take(count).Count(entry => !ReferenceEquals(entry.Source.Text, entry.Text)) };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Unavailable("Rule analysis timed out. Try scanning fewer sources.");
        }
        catch (Exception error) when (error is IOException or JsonException)
        {
            token.ThrowIfCancellationRequested();
            return Unavailable("PowerShell returned an incomplete rule analysis report.");
        }
        finally
        {
            try
            {
                if (!worker.HasExited)
                {
                    worker.Kill(entireProcessTree: true);
                    await worker.WaitForExitAsync().ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
        }

        WorkspaceDiagnosticScan Unavailable(string message) =>
            new([], 0, skipped, sources.SkippedSources, limited) { AnalyzerStatus = message };
    }

    private static string? FindPowerShellOnPath()
    {
        var executable = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var path = entry.Trim('"');
            if (!Path.IsPathFullyQualified(path)) continue;
            var candidate = Path.Combine(path, executable);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader, CancellationToken token)
    {
        var output = new StringBuilder();
        var buffer = new char[8192];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > MaxResponse) throw new IOException("Analyzer response limit exceeded.");
            output.Append(buffer, 0, count);
        }
        return output.ToString();
    }

    private static ParseIssue? ProjectRow(string original, string analyzed, List<(int Start, int End)> lines, Row row) =>
        row is { Rule.Length: > 0 and <= 96, Message.Length: > 0, Severity: "Error" or "Warning" or "Information",
            Line: > 0, Column: > 0, Start: >= 0 } && row.End > row.Start && row.End <= original.Length &&
        original.AsSpan(row.Start, row.End - row.Start).SequenceEqual(analyzed.AsSpan(row.Start, row.End - row.Start))
            ? new ParseIssue(row.Message, row.Line, row.Column, original[row.Start..row.End], row.Start, row.End)
                { RuleId = row.Rule, RuleSeverity = row.Severity, Correction = ProjectCorrection(original, analyzed, lines, row) }
            : null;

    private static ScriptRuleCorrection? ProjectCorrection(string original, string analyzed, List<(int Start, int End)> lines, Row row)
    {
        if (row.Fix is not { Text.Length: <= 1024 } fix ||
            !TryOffset(fix.StartLine, fix.StartColumn, out var start) || !TryOffset(fix.EndLine, fix.EndColumn, out var end) ||
            end < start || end - start > 1024 || start > row.End || end < row.Start) return null;
        var before = original.AsSpan(start, end - start);
        if (before.SequenceEqual(fix.Text) || !before.SequenceEqual(analyzed.AsSpan(start, end - start)))
            return null;

        return new(start, before.ToString(), fix.Text, fix.Description ?? "Apply the suggested rule correction.");

        bool TryOffset(int line, int column, out int offset)
        {
            offset = 0;
            if (line <= 0 || line > lines.Count || column <= 0) return false;
            var range = lines[line - 1];
            if (column - 1 > range.End - range.Start) return false;
            offset = range.Start + column - 1;
            return true;
        }
    }

    private static List<(int Start, int End)> GetLines(string text)
    {
        var lines = new List<(int Start, int End)>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\r' or '\n')) continue;
            lines.Add((start, i));
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            start = i + 1;
        }
        lines.Add((start, text.Length));
        return lines;
    }

    private sealed record Reply(string? Status, Row[]? Rows);
    private sealed record Row(int Index, string? Rule, string? Severity, string? Message,
        int Start, int End, int Line, int Column, Correction? Fix);
    private sealed record Correction(int StartLine, int StartColumn, int EndLine, int EndColumn, string? Text, string? Description);
}
