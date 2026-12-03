using System.Management.Automation.Language;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandBuilderTests
{
    [Theory]
    [InlineData("O'Brien; $(throw 'ran') #", "'O''Brien; $(throw ''ran'') #'")]
    [InlineData("x\u2019; Write-Output X; #", "'x\u2019\u2019; Write-Output X; #'")]
    [InlineData("", "''")]
    public void StringValuesContainExactlyOneLiteralArgument(string value, string literal)
    {
        var parameter = new CommandBuilderField(new("Name", "String", false, null, false))
        {
            Value = value, Included = true
        };
        Assert.True(parameter.TryFormat(out var formatted, out var error), error);
        Assert.Equal("-Name " + literal, formatted);
        var tree = Parser.ParseInput("Invoke-Test " + formatted, out _, out var errors);
        Assert.Empty(errors);
        var command = Assert.Single(tree.FindAll(node => node is CommandAst, true).Cast<CommandAst>());
        Assert.Equal(value, Assert.IsType<StringConstantExpressionAst>(command.CommandElements[2]).Value);
    }

    [Theory]
    [InlineData("Int32", "-42", "'-42'")]
    [InlineData("UInt64", "18446744073709551615", "'18446744073709551615'")]
    [InlineData("Boolean", " FALSE ", "$false")]
    [InlineData("String[]", "Relay, west\r\nRelay $east", "@('Relay, west', 'Relay $east')")]
    [InlineData("Boolean[]", "True\nfalse", "@($true, $false)")]
    public void FormatsOnlyTheReviewedArguments(string type, string value, string expected)
    {
        var parameter = new CommandBuilderField(new("Field", type, true, null, false)) { Value = value };
        Assert.True(parameter.TryFormat(out var formatted, out var error), error);
        Assert.Equal("-Field " + expected, formatted);
        parameter.Included = false;
        Assert.False(parameter.TryFormat(out _, out error));
        Assert.Contains("Include", error);
    }

    [Theory]
    [InlineData("UInt32", "-1")]
    [InlineData("Int32", "2147483648")]
    [InlineData("Double", "Infinity")]
    [InlineData("Boolean", "$false")]
    [InlineData("String", "First\nSecond")]
    [InlineData("ScriptBlock", "Get-Process")]
    public void RejectsInvalidAndNonLiteralInput(string type, string value)
    {
        var parameter = new CommandBuilderField(new("Field", type, true, null, false)) { Value = value };
        Assert.False(parameter.TryFormat(out var formatted, out var error));
        Assert.Null(formatted);
        Assert.Contains("-Field", error);
    }
}
