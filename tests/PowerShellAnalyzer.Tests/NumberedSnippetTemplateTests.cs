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
    [InlineData("$TM_FILENAME", "Editor variables")]
    [InlineData("$1$2", "adjacent")]
    [InlineData("$0 $0", "one $0")]
    [InlineData("$2048", "0 to 999")]
    [InlineData("${1|on,off|}", "Choice lists")]
    [InlineData("${1:prefix $2}", "Nested fields")]
    public void RefusesTemplatesThatCannotBeInsertedWithTheirOriginalSemantics(string template, string reason)
    {
        Assert.False(NumberedSnippetTemplate.TryParse(template, out var layout, out var error));
        Assert.Null(layout);
        Assert.Contains(reason, error);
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
}
