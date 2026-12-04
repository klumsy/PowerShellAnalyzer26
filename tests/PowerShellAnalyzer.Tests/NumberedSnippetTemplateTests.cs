using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class NumberedSnippetTemplateTests
{
    [Fact]
    public void UsesFieldNumbersInsteadOfDefaultTextAndResolvesForwardMirrors()
    {
        var template = "$2 = ${1:North} + ${2:North} + 'North'; $0 # done";
        Assert.True(NumberedSnippetTemplate.TryParse(template, out var layout, out var error), error);
        Assert.Equal("North = North + North + 'North';  # done", layout!.Text);
        Assert.Equal([2, 1, 2], layout.Fields.Select(field => field.Number));
        Assert.Equal([0, 8, 16], layout.Fields.Select(field => field.Offset));
        Assert.Equal(layout.Text.IndexOf('#') - 1, layout.FinalOffset);
        Assert.Equal(3, layout.FieldsBeforeFinal);
    }

    [Fact]
    public void LiteralDollarSignsAndSlashesAreNotInterpretedAsPowerShellOrEditorVariables()
    {
        var template = @"\$env:HOME + 'C:\\logs' + ${1:\$variable\}}; $0";
        Assert.True(NumberedSnippetTemplate.TryParse(template, out var layout, out var error), error);
        Assert.Equal(@"$env:HOME + 'C:\logs' + $variable}; ", layout!.Text);
        Assert.Equal("$variable}", Assert.Single(layout.Fields).Text);
    }

    [Theory]
    [InlineData("$0$1", 0)]
    [InlineData("$1$0", 1)]
    [InlineData("$1", 1)]
    public void RetainsTheOrderOfACaretAndAnEmptyFieldAtTheSameOffset(string template, int preceding)
    {
        Assert.True(NumberedSnippetTemplate.TryParse(template, out var layout, out var error), error);
        Assert.Equal(0, layout!.FinalOffset);
        Assert.Equal(preceding, layout.FieldsBeforeFinal);
        Assert.Equal(new NumberedSnippetField(1, 0, ""), Assert.Single(layout.Fields));
    }

    [Theory]
    [InlineData("$CLIPBOARD", "Editor variables")]
    [InlineData("$0 $0", "one $0")]
    [InlineData("$2048", "0 to 999")]
    [InlineData("${1|on,off}", "close the list")]
    [InlineData("${1|on,off|} ${1:unknown}", "conflicting defaults")]
    [InlineData("${1|on,off|} ${1|off,on|}", "conflicting")]
    [InlineData("${1|line\nbreak,off|}", "single-line")]
    [InlineData("${TM_FILENAME/(.*/$1/}", "invalid regex")]
    [InlineData("${TM_FILENAME/(?=a)/x/}", "unsupported syntax")]
    [InlineData("${TM_FILENAME/(.*)/${1:+x}/}", "Conditional replacements")]
    [InlineData("${TM_FILENAME/a/x/gg}", "options")]
    [InlineData("${TM_FILENAME/a/x}/}", "replacement")]
    [InlineData("Word: ${1/(.*)/${1:/upcase}/}", "separate editable occurrence")]
    [InlineData("${TM_SELECTED_TEXT:$1}", "Nested fields")]
    [InlineData("${1:prefix $1}", "cycle")]
    [InlineData("${1:$2} ${2:${1/(.*)/${1:/upcase}/}}", "cycle")]
    [InlineData("${1:$2 $0} $0", "one $0")]
    public void RefusesTemplatesThatCannotBeInsertedWithTheirOriginalSemantics(string template, string reason)
    {
        Assert.False(NumberedSnippetTemplate.TryParse(template, out var layout, out var error));
        Assert.Null(layout);
        Assert.Contains(reason, error);
    }

    [Fact]
    public void PreservesTheSourceOrderOfAdjacentEmptyFieldsAndTheirMirrors()
    {
        Assert.True(NumberedSnippetTemplate.TryParse("$2$0$1$2$1", out var layout, out var error), error);
        Assert.Equal("", layout!.Text);
        Assert.Equal([2, 1, 2, 1], layout.Fields.Select(field => field.Number));
        Assert.All(layout.Fields, field => Assert.Equal(0, field.Offset));
        Assert.Equal((0, 1), (layout.FinalOffset, layout.FieldsBeforeFinal));
    }

    [Fact]
    public void RendersNestedDefaultsAndMirrorsWithExplicitParentRanges()
    {
        const string template = "${1/(.*)/${1:/upcase}/} <$1> ${1:Get-${2:${3:North}}$0!} $2";
        Assert.True(NumberedSnippetTemplate.TryParse(template, out var layout, out var error), error);
        Assert.Equal("GET-NORTH! <Get-North!> Get-North! North", layout!.Text);
        Assert.Equal([1, 1, 2, 3, 1, 2], layout.Fields.Select(field => field.Number));
        Assert.Equal([-1, -1, 1, 2, -1, -1], layout.Fields.Select(field => field.ParentIndex));
        Assert.Equal([3, 2, 1], layout.UpdateOrder);
        Assert.Equal(1, layout.FinalParentIndex);
        Assert.Equal(layout.Text.IndexOf('!', layout.Text.IndexOf('<')), layout.FinalOffset);
    }

    [Fact]
    public void LegacyFieldsConvertToExactNumberedRangesWithoutChangingTheScript()
    {
        var legacy = new SnippetDefinition("Report", "", "$Site = 'North'\r\nWrite-Output $Site", ["Site", "North"]);
        var template = NumberedSnippetTemplate.ToPortableBody(legacy);
        Assert.True(NumberedSnippetTemplate.TryParse(template, out var layout, out var error), error);
        Assert.Equal(legacy.ScriptText, layout!.Text);
        Assert.Equal([1, 2, 1], layout.Fields.Select(field => field.Number));
    }

    [Fact]
    public void OrderedChoicesSupplyTheFirstValueToEarlierMirrorsAndDecodeOnlyChoiceEscapes()
    {
        const string template = """$2: ${2|North\, Dock,West\|East,C:\\Temp,$true,|}; ${1:Report}$0.""";
        Assert.True(NumberedSnippetTemplate.TryParse(template, out var layout, out var error), error);
        Assert.Equal("North, Dock: North, Dock; Report.", layout!.Text);
        Assert.Equal([2, 2, 1], layout.Fields.Select(field => field.Number));
        Assert.Equal(["North, Dock", "West|East", @"C:\Temp", "$true", ""], layout.Fields[0].Choices);
        Assert.Equal(layout.Fields[0].Choices, layout.Fields[1].Choices);
        Assert.Equal(layout.Text.Length - 1, layout.FinalOffset);
    }

    [Fact]
    public void ExpandsOnlyCapturedEditorContextAndPreservesRelativeIndentation()
    {
        var folder = Path.Combine(Path.GetTempPath(), "Harbor Survey");
        var path = Path.Combine(folder, "Check Relay.ps1");
        const string template = "# ${TM_FILENAME_BASE} at ${TM_DIRECTORY}\nif (\\$true) {\n    ${TM_SELECTED_TEXT:Write-Output 'empty'}\n    ${1:$TM_FILENAME}\n}\n$0";
        Assert.True(NumberedSnippetTemplate.TryParse(template, out var preview, out var error), error);
        Assert.Contains("<selection>", preview!.Text);
        Assert.DoesNotContain(folder, preview.Text);

        var context = new NumberedSnippetContext("Write-Output '$TM_FILENAME'\r\n    Write-Output 2", "    ", "Check Relay.ps1", path);
        Assert.True(NumberedSnippetTemplate.TryParse(template, context, out var layout, out error), error);
        Assert.Equal($"# Check Relay at {folder}\nif ($true) {{\n    Write-Output '$TM_FILENAME'\r\n    Write-Output 2\n    Check Relay.ps1\n}}\n", layout!.Text);
        Assert.Equal("Check Relay.ps1", Assert.Single(layout.Fields).Text);

        Assert.True(NumberedSnippetTemplate.TryParse(template, context with { SelectedText = "", FilePath = null }, out var empty, out error), error);
        Assert.Contains("    Write-Output 'empty'", empty!.Text);
        Assert.DoesNotContain(folder, empty.Text);
    }

    [Fact]
    public void SeparatesEditableFieldsFromTransformedMirrorsAndUsesActualEditorContext()
    {
        const string template = """${2/(.*)/${1:/upcase}/} - ${2:${TM_FILENAME_BASE/[ _]+/-/g}} - ${2/(.*)/${1:/capitalize}/}$0!""";
        var context = new NumberedSnippetContext("", "", "north dock.ps1", null);
        Assert.True(NumberedSnippetTemplate.TryParse(template, context, out var layout, out var error), error);
        Assert.Equal("NORTH-DOCK - north-dock - North-dock!", layout!.Text);
        Assert.Equal(["NORTH-DOCK", "north-dock", "North-dock"], layout.Fields.Select(field => field.Text));
        Assert.Equal(13, Assert.Single(layout.Fields, field => field.Transform is null).Offset);
        Assert.Equal(layout.Text.Length - 1, layout.FinalOffset);
    }

    [Theory]
    [InlineData("${TM_SELECTED_TEXT/(north)/${1:/downcase}/gi}", "NORTH / North / east", "north / north / east")]
    [InlineData("${TM_SELECTED_TEXT/(north)/${1:/downcase}/i}", "NORTH / North", "north / North")]
    [InlineData("${TM_SELECTED_TEXT/zz/no/}", "station", "station")]
    [InlineData("${TM_SELECTED_TEXT/(a)?(b)/${1}-$2-$0/}", "b", "-b-b")]
    [InlineData("${TM_SELECTED_TEXT/^b/X/m}", "a\nb", "a\nX")]
    [InlineData("${TM_SELECTED_TEXT/a.b/X/s}", "a\nb", "X")]
    [InlineData("${TM_SELECTED_TEXT//X/g}", "ab", "XaXbX")]
    [InlineData("""${TM_SELECTED_TEXT/a\/b/\/$0-\$-\}-\\/}""", "a/b", "/a/b-$-}-\\")]
    public void AppliesDocumentedRegexSubset(string template, string input, string expected)
    {
        var context = new NumberedSnippetContext(input, "", "Draft.ps1", null);
        Assert.True(NumberedSnippetTemplate.TryParse(template, context, out var layout, out var error), error);
        Assert.Equal(expected, layout!.Text);
    }

    [Fact]
    public void StopsTransformExpansionBeforeRepeatingLargeCaptures()
    {
        var context = new NumberedSnippetContext(new string('x', 10_000), "", "Draft.ps1", null);
        Assert.False(NumberedSnippetTemplate.TryParse("${TM_SELECTED_TEXT/(.+)/$1$1/}", context, out var layout, out var error));
        Assert.Null(layout);
        Assert.Contains("snippet transform exceeded", error);
    }

    [Fact]
    public void RejectsOversizedExpansionWithoutDroppingTheSelectedTextIntoThePreview()
    {
        var context = new NumberedSnippetContext(new string('x', 10_000), "", "Draft.ps1", null);
        Assert.False(NumberedSnippetTemplate.TryParse("$TM_SELECTED_TEXT + $TM_SELECTED_TEXT", context, out var layout, out var error));
        Assert.Null(layout);
        Assert.Contains("16,384", error);
    }
}
