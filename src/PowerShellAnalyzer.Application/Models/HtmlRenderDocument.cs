namespace PowerShellAnalyzer.Application.Models;

public sealed record HtmlRenderDocument(string Title, IReadOnlyList<HtmlRenderBlock> Blocks);

public abstract record HtmlRenderBlock;

public sealed record HtmlHeadingBlock(string Text, int Level) : HtmlRenderBlock;

public sealed record HtmlParagraphBlock(string Text) : HtmlRenderBlock;

public sealed record HtmlPreformattedBlock(string Text) : HtmlRenderBlock;

public sealed record HtmlListBlock(bool Ordered, IReadOnlyList<string> Items) : HtmlRenderBlock;

public sealed record HtmlTableBlock(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows) : HtmlRenderBlock;
