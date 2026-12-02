using System.Xml;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class XmlOutlineTests
{
    private readonly XmlPresentationService _service = new();

    [Fact]
    public void SpansMatchTheRenderedTextForNamespacesMixedContentAndQuotedAttributes()
    {
        var preview = _service.Format("""
            <fleet xmlns:r="urn:relay">
              <!-- <ignored/> -->
              <r:relay id="west" label="a > b"/>
              <r:relay name="north">
                <label><![CDATA[<not-an-element/>]]></label>
              </r:relay>
            </fleet>
            """);

        Assert.True(preview.IsWellFormed);
        Assert.False(preview.IsOutlineLimited);
        Assert.Equal(new[] { "fleet", "r:relay", "r:relay", "label" }, preview.Elements.Select(row => row.Name));
        var root = preview.Elements[0];
        var west = preview.Elements[1];
        var north = preview.Elements[2];
        Assert.Equal(preview.Text, preview.Text[root.Start..root.End]);
        Assert.Equal("west", west.Key);
        Assert.StartsWith("<r:relay id=\"west\"", preview.Text[west.Start..west.End]);
        Assert.EndsWith("/>", preview.Text[west.Start..west.End]);
        Assert.False(west.CanFold);
        Assert.Equal("north", north.Key);
        Assert.Equal("/fleet/r:relay", north.Path);
        Assert.Equal(4, north.Line);
        Assert.EndsWith("</r:relay>", preview.Text[north.Start..north.End]);
        Assert.True(north.CanFold);
        Assert.False(preview.Elements[3].CanFold);
    }

    [Fact]
    public void FormatsAreIsolatedToTheSelectedNodeOrFragment()
    {
        var document = new XmlDocument();
        document.LoadXml("""<fleet xmlns:r="urn:relay"><r:relay id="west"><r:port>9</r:port></r:relay><other/></fleet>""");
        var subtree = _service.FormatNode(document.DocumentElement!.FirstChild!);
        Assert.True(subtree.IsWellFormed);
        Assert.Contains("xmlns:r=\"urn:relay\"", subtree.Text);
        Assert.DoesNotContain("fleet", subtree.Text);
        Assert.DoesNotContain("other", subtree.Text);
        Assert.Equal(new[] { "/r:relay", "/r:relay/r:port" }, subtree.Elements.Select(row => row.Path));

        var fragment = document.CreateDocumentFragment();
        fragment.InnerXml = "<west/>\r\n<north><port/></north>";
        var partial = _service.FormatNode(fragment);
        Assert.True(partial.IsWellFormed);
        Assert.Equal(new[] { "/west", "/north", "/north/port" }, partial.Elements.Select(row => row.Path));
        Assert.Equal("<port />", partial.Text[partial.Elements[2].Start..partial.Elements[2].End]);
    }

    [Theory]
    [InlineData("<report><unfinished></report>")]
    [InlineData("<!DOCTYPE report [<!ENTITY value 'expanded'>]><report>&value;</report>")]
    public void UnsafeOrMalformedTextStaysVisibleWithoutAnOutline(string text)
    {
        var preview = _service.Format(text);
        Assert.False(preview.IsWellFormed);
        Assert.Equal(text, preview.Text);
        Assert.NotNull(preview.ErrorMessage);
        Assert.Empty(preview.Elements);
    }

    [Fact]
    public void CappingTheIndexKeepsCompleteSpansForIndexedParents()
    {
        var preview = _service.Format("<fleet>" + string.Concat(Enumerable.Repeat("<relay><port/></relay>", 2200)) + "</fleet>");
        Assert.True(preview.IsOutlineLimited);
        Assert.Equal(4096, preview.Elements.Count);
        var root = preview.Elements[0];
        Assert.Equal(preview.Text.Length, root.End);
        Assert.True(root.CanFold);
        Assert.All(preview.Elements, row =>
        {
            Assert.True(row.Start < row.End);
            Assert.Equal('<', preview.Text[row.Start]);
            Assert.Equal('>', preview.Text[row.End - 1]);
        });
    }
}
