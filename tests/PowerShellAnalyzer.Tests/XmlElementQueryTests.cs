using System.Xml;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class XmlElementQueryTests
{
    [Fact]
    public void ResolvesDefaultAndReboundNamespacesWithoutConflatingRepeatedElements()
    {
        var snapshot = new XmlPresentationService().Format("""
            <fleet xmlns="urn:fleet" xmlns:r="urn:alpha">
              <r:relay id="first" rate="15"/>
              <r:relay id="second" rate="21" display="yes"/>
              <region xmlns:r="urn:beta"><r:relay id="third" rate="55"/></region>
            </fleet>
            """);
        var token = TestContext.Current.CancellationToken;
        var selected = XmlElementQuery.Find(snapshot, "/_:fleet/r1:relay[@display][@rate>=20][1]", token);
        Assert.Null(selected.Error);
        Assert.Contains("_ = urn:fleet", selected.NamespaceHint);
        Assert.Contains("r1 = urn:alpha", selected.NamespaceHint);
        Assert.Contains("r2 = urn:beta", selected.NamespaceHint);
        var element = Assert.Single(selected.Matches);
        Assert.Equal("second", element.Key);
        Assert.Contains("id=\"second\"", snapshot.Text[element.Start..element.End]);
        var rebound = XmlElementQuery.Find(snapshot, "//r2:relay[@id='third']", token);
        var nested = Assert.Single(rebound.Matches);
        Assert.Equal("third", nested.Key);
        Assert.NotEqual(element.Start, nested.Start);
        Assert.NotNull(XmlElementQuery.Find(snapshot, "//r:relay", token).Error);
    }

    [Fact]
    public void UsesTheCapturedFragmentAsTheQueryRoot()
    {
        var document = new XmlDocument();
        var fragment = document.CreateDocumentFragment();
        fragment.InnerXml = "<port id='first'/><cluster xmlns='urn:device'><port id='second'/><port id='third'/></cluster>";
        var result = new XmlPresentationService().FormatNode(fragment);
        var query = XmlElementQuery.Find(result, "/_:cluster/_:port[2]", TestContext.Current.CancellationToken);
        Assert.Null(query.Error);
        Assert.Equal("third", Assert.Single(query.Matches).Key);
    }

    [Theory]
    [InlineData("count(//device)")]
    [InlineData("//device/@id")]
    [InlineData("//device[//device]")]
    [InlineData("//device[document('test')]")]
    [InlineData("//device/../../device")]
    [InlineData("//device | //device")]
    public void RefusesExpressionsOutsideTheBoundedElementPathSyntax(string expression)
    {
        var snapshot = new XmlPresentationService().Format("<rack><device id='a'/></rack>");
        var query = XmlElementQuery.Find(snapshot, expression, TestContext.Current.CancellationToken);
        Assert.Empty(query.Matches);
        Assert.NotNull(query.Error);
    }

    [Fact]
    public void LimitsLargeMatchListsWithoutGuessingAtAnIncompleteOutline()
    {
        var service = new XmlPresentationService();
        var xml = "<rack>" + string.Concat(Enumerable.Range(1, 300).Select(id => $"<device id='{id}'/>")) + "</rack>";
        var token = TestContext.Current.CancellationToken;
        var snapshot = service.Format(xml);
        var matches = XmlElementQuery.Find(snapshot, "//device", token);
        Assert.Equal(256, matches.Matches.Count);
        Assert.True(matches.IsLimited);
        Assert.Equal("256", matches.Matches[^1].Key);
        Assert.False(XmlElementQuery.IsAvailable(snapshot with { IsOutlineLimited = true }));
        Assert.Empty(XmlElementQuery.Find(snapshot with { IsOutlineLimited = true }, "//device", token).Matches);
        Assert.False(XmlElementQuery.IsAvailable(service.Format("<!DOCTYPE rack [<!ENTITY x SYSTEM 'file:///not-read'>]><rack>&x;</rack>")));
    }
}
