using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SdkCompletionFamilyTests
{
    public static TheoryData<string, string, string, CompletionKind, string[]> BuiltInFamilies => new()
    {
        { "[", "System.UriBuil", "]::new()", CompletionKind.Type, ["System.UriBuilder"] },
        { "using namespace ", "System.Te", " # keep", CompletionKind.Namespace, ["System.Text"] },
        { "using ", "", " System.Text", CompletionKind.Keyword, ["assembly", "module", "namespace", "type"] },
        // PowerShell projects actual CLR fields and events as Property, with their signatures in the tooltip.
        { "([System.ValueTuple[int,int]]::new(1,2)).", "Ite", " + 1", CompletionKind.Property, ["Item1", "Item2"] },
        { "[System.Console]::", "CancelKeyP", " | Out-Null", CompletionKind.Property, ["CancelKeyPress"] },
        { "Get-Item ", "Variable::PSVers", " | Out-String", CompletionKind.ProviderItem, ["Variable::PSVersionTable"] },
    };

    [Theory]
    [MemberData(nameof(BuiltInFamilies))]
    public async Task ProjectsBuiltInCandidatesInSdkOrderWithExactSpans(
        string before, string token, string after, CompletionKind kind, string[] expected)
    {
        await using var session = new PowerShellSession("sdk-completion-families");
        var matches = await session.CompleteAsync(before + token + after, before.Length + token.Length,
            TestContext.Current.CancellationToken);

        Assert.Equal(expected, matches.Select(item => item.CompletionText));
        Assert.All(matches, item =>
        {
            Assert.Equal(kind, item.Kind);
            Assert.Equal(before.Length, item.ReplacementIndex);
            Assert.Equal(token.Length, item.ReplacementLength);
            Assert.False(string.IsNullOrWhiteSpace(item.ListItemText));
            Assert.False(string.IsNullOrWhiteSpace(item.ToolTip));
        });

        if (before == "[System.Console]::")
        {
            Assert.Contains(nameof(ConsoleCancelEventHandler), Assert.Single(matches).ToolTip);
        }
        else if (expected[0] == "Item1")
        {
            Assert.Equal(["int Item1", "int Item2"], matches.Select(item => item.ToolTip));
        }
    }

    [Fact]
    public async Task QualifiedFileSystemCompletionReplacesTheWholeQuotedPath()
    {
        using var fixture = new QualifiedFileSystemCompletionFixture();
        await using var session = new PowerShellSession("sdk-qualified-provider");
        var matches = await session.CompleteAsync(fixture.Draft, fixture.Caret, TestContext.Current.CancellationToken);

        fixture.AssertMatches(matches);
    }

    [Fact]
    public async Task NativeHistoryCompletionUsesExactSourceAndIsolatedRunspaceHistory()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var first = new PowerShellSession("sdk-history-one");
        await using var second = new PowerShellSession("sdk-history-two");
        const string old = "  'PsaSdkHistory older'  ";
        const string recent = "'PsaSdkHistory newer'\n'and another line'";
        const string privateCommand = "'PsaSdkHistory opted-out'";
        const string other = "'PsaSdkHistory separate'";
        await ExecuteAsync(first, new ExecutionRequest(old, ExecutionKind.SingleLine));
        await ExecuteAsync(first, new ExecutionRequest(privateCommand, AddToHistory: false));
        await ExecuteAsync(first, new ExecutionRequest(recent));
        await ExecuteAsync(second, new ExecutionRequest(other, ExecutionKind.SingleLine));
        await first.GetPromptTextAsync(cancellationToken);

        const string query = "#PsaSdkHistory";
        var firstResults = await first.CompleteAsync(query + "\n42", query.Length, cancellationToken);
        var secondResults = await second.CompleteAsync(query, query.Length, cancellationToken);
        AssertHistoryMatches(firstResults, replacementLength: query.Length, recent, old);
        AssertHistoryMatches(secondResults, replacementLength: query.Length, other);

        var firstHistory = await ExecuteAsync(first, new ExecutionRequest("Get-History", AddToHistory: false));
        var secondHistory = await ExecuteAsync(second, new ExecutionRequest("Get-History", AddToHistory: false));
        var firstEntries = firstHistory.OutputObjects.Cast<HistoryInfo>().ToArray();
        Assert.Equal([old, recent], firstEntries.Select(item => item.CommandLine));
        Assert.Equal([other], secondHistory.OutputObjects.Cast<HistoryInfo>().Select(item => item.CommandLine));
        Assert.All(firstEntries, item => Assert.Equal(PipelineState.Completed, item.ExecutionStatus));

        var byId = $"#{firstEntries[0].Id}";
        AssertHistoryMatches(await first.CompleteAsync(byId, byId.Length, cancellationToken), byId.Length, old);
    }

    [Fact]
    public async Task DscConfigurationSuppliesDynamicKeywordsWhenSupportedByTheSdk()
    {
        DscCompletionFixture.RequireSupportedParser();
        await using var session = new PowerShellSession("sdk-dsc-keywords");
        var matches = await session.CompleteAsync(DscCompletionFixture.Draft, DscCompletionFixture.Caret, TestContext.Current.CancellationToken);

        var node = Assert.Single(matches, item => item.CompletionText == "Node");
        Assert.Equal(CompletionKind.DynamicKeyword, node.Kind);
        Assert.Equal("Node", node.ListItemText);
        Assert.Equal(DscCompletionFixture.Before.Length, node.ReplacementIndex);
        Assert.Equal(DscCompletionFixture.Token.Length, node.ReplacementLength);
    }

    private static async Task<ExecutionSummary> ExecuteAsync(PowerShellSession session, ExecutionRequest request)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var reader = await session.ExecuteAsync(request, cancellationToken);
        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(cancellationToken))
        {
            events.Add(item);
        }

        var completed = Assert.Single(events.OfType<ExecutionCompletedEvent>());
        Assert.Empty(completed.Summary.Errors);
        return completed.Summary;
    }

    private static void AssertHistoryMatches(IReadOnlyList<CompletionItem> matches, int replacementLength, params string[] expected)
    {
        Assert.Equal(expected, matches.Select(item => item.CompletionText));
        Assert.All(matches, item =>
        {
            Assert.Equal(CompletionKind.History, item.Kind);
            Assert.Equal(0, item.ReplacementIndex);
            Assert.Equal(replacementLength, item.ReplacementLength);
            Assert.Equal(item.CompletionText, item.ListItemText);
            Assert.Equal(item.CompletionText, item.ToolTip);
        });
    }
}

internal static class DscCompletionFixture
{
    public const string Before = "configuration PsaProbe { ";
    public const string Token = "Nod";
    public const string After = " }";
    public const string Draft = Before + Token + After;
    public static int Caret => Before.Length + Token.Length;

    public static void RequireSupportedParser()
    {
        // Probe parsing, not completion, so a completion regression cannot turn this into a skip.
        var probe = Parser.ParseInput("configuration PsaProbe { Node 'localhost' { } }", out _, out var errors);
        Assert.SkipUnless(probe.Find(ast => ast is DynamicKeywordStatementAst &&
            ast.Extent.Text.StartsWith("Node ", StringComparison.Ordinal), searchNestedScriptBlocks: true) is not null,
            $"The embedded PowerShell parser cannot load DSC Node syntax: {string.Join(", ", errors.Select(error => error.ErrorId))}.");
    }
}

internal sealed class QualifiedFileSystemCompletionFixture : IDisposable
{
    public const string Before = "Get-Item ";
    public const string After = " | Out-String";
    public const string FileName = "Probe file.txt";
    public const string FolderName = "Probe Folder";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-qualified-completion-");

    public QualifiedFileSystemCompletionFixture()
    {
        File.WriteAllText(Path.Combine(_root.FullName, FileName), "");
        _root.CreateSubdirectory(FolderName);
    }

    public string Token => QualifiedPath("Probe");
    public string Draft => Before + Token + After;
    public int Caret => Before.Length + Token.Length;
    public string QualifiedPath(string name) => $"\"FileSystem::{Path.Combine(_root.FullName, name)}\"";

    public void AssertMatches(IReadOnlyList<CompletionItem> matches)
    {
        Assert.Equal(2, matches.Count);
        AssertCandidate(FileName, CompletionKind.ProviderItem);
        AssertCandidate(FolderName, CompletionKind.ProviderContainer);

        void AssertCandidate(string name, CompletionKind kind)
        {
            var candidate = Assert.Single(matches, item => item.ListItemText == name);
            Assert.Equal(QualifiedPath(name), candidate.CompletionText);
            Assert.Equal(kind, candidate.Kind);
            Assert.Equal(Before.Length, candidate.ReplacementIndex);
            Assert.Equal(Token.Length, candidate.ReplacementLength);
        }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
