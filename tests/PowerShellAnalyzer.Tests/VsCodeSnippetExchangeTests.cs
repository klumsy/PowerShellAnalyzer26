using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class VsCodeSnippetExchangeTests
{
    internal const string ImportSource = """
        {
          // Document shared across editor installs
          "Route report": {
            "prefix": ["route-report", "rr"],
            "scope": "powershell, shellscript",
            "description": "Create a reusable route report.",
            "body": [
              "# A report for ${2:North}",
              "Write-Output '${1:North}: $2'",
              "Write-Output '\\$literal'",
              "$0# end of report",
            ],
          },
          "Output favorite": {
            "prefix": "favorite",
            "body": "Write-Output 'favorite'",
          },
          "ReadingFunction": {
            "body": "Write-Output 'collision'",
          },
          "Template variables": {
            "body": "$CLIPBOARD"
          },
          "Foreign language": {
            "scope": "python",
            "body": "print('hello')"
          }
        }
        """;

    [Fact]
    public async Task AcceptsJsoncAndScopeWithoutTurningSkippedEntriesIntoPlainText()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-snippet-exchange-");
        try
        {
            var input = Path.Combine(root.FullName, "routes.code-snippets");
            await File.WriteAllTextAsync(input, ImportSource, new System.Text.UTF8Encoding(true), token);
            var rows = await new VsCodeSnippetExchange().ReadAsync(input, token);
            Assert.Equal(5, rows.Count);
            Assert.Equal(["route-report", "rr"], rows[0].Definition!.Prefixes);
            Assert.Contains("Write-Output 'North: North'", rows[0].Preview);
            Assert.Contains("Write-Output '$literal'", rows[0].Preview);
            Assert.Equal(2, rows[0].FieldCount);
            Assert.Equal(0, rows[1].FieldCount);
            Assert.Contains("Editor variables", rows[3].Issue);
            Assert.Contains("Not scoped", rows[4].Issue);
            Assert.Null(rows[3].Definition);
            Assert.Null(rows[4].Definition);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ExportRoundTripsExactLegacyAndNumberedSnippetsAndNeverOverwrites()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-snippet-roundtrip-");
        try
        {
            var destination = Path.Combine(root.FullName, "saved.code-snippets");
            var service = new VsCodeSnippetExchange();
            var original = new SnippetDefinition("Previous style", "", "$Station = 'West'\r\n$Station", ["Station"]);
            var numbered = new SnippetDefinition("Numbered", "With fields", "Write-Output '$1' $0",
                UsesTabStops: true, Prefixes: ["nf"]);
            var contextual = new SnippetDefinition("Region", "With context", "#region ${1|Report,Check|} $TM_FILENAME_BASE\n${TM_SELECTED_TEXT}\n#endregion\n$0",
                UsesTabStops: true);
            await service.WriteNewAsync(destination, [original, numbered, contextual], token);
            var originalBytes = await File.ReadAllBytesAsync(destination, token);
            var loaded = await service.ReadAsync(destination, token);
            Assert.Equal(original.ScriptText, loaded[0].Preview);
            Assert.Equal(1, loaded[0].FieldCount);
            Assert.Equal([1, 1], Parse(loaded[0]).Fields.Select(field => field.Number));
            Assert.Equal(numbered.ScriptText, loaded[1].Definition!.ScriptText);
            Assert.Equal(numbered.Prefixes, loaded[1].Definition!.Prefixes);
            Assert.Equal(contextual.ScriptText, loaded[2].Definition!.ScriptText);
            Assert.Equal(["Report", "Check"], Assert.Single(Parse(loaded[2]).Fields).Choices);
            Assert.Contains("#region Report <filename base>\n<selection>", loaded[2].Preview);
            await Assert.ThrowsAnyAsync<IOException>(() => service.WriteNewAsync(destination, [numbered], token));
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(destination, token));
            Assert.Single(root.EnumerateFiles());
        }
        finally { root.Delete(recursive: true); }

        static NumberedSnippetLayout Parse(SnippetExchangeEntry row)
        {
            Assert.True(NumberedSnippetTemplate.TryParse(row.Definition!.ScriptText, out var layout, out var error), error);
            return layout!;
        }
    }
}
