namespace PowerShellAnalyzer.Application.Models;

public sealed record HelpContent(
    string Query,
    string CommandName,
    string ResolvedCommandName,
    string? ModuleName,
    string? CommandType,
    string? AliasTarget,
    string Synopsis,
    IReadOnlyList<string> SyntaxItems,
    IReadOnlyList<string> DescriptionParagraphs,
    IReadOnlyList<HelpParameter> Parameters,
    IReadOnlyList<HelpExample> Examples,
    IReadOnlyList<string> InputTypes,
    IReadOnlyList<string> OutputTypes,
    IReadOnlyList<string> Notes,
    IReadOnlyList<HelpLink> RelatedLinks,
    string? OnlineHelpUri,
    string RawText,
    bool IsPartialLocalHelp = false,
    bool HasOnlineEnrichment = false)
{
    public bool HasOnlineHelp => !string.IsNullOrWhiteSpace(OnlineHelpUri);
    public IReadOnlyList<ConceptHelpSection> ConceptSections { get; init; } = [];
}

public sealed record ConceptHelpSection(string Heading, IReadOnlyList<ConceptHelpBlock> Blocks);

public sealed record ConceptHelpBlock(string Text, bool IsCode);

public sealed record HelpParameter(
    string Name,
    string TypeName,
    string Required,
    string Position,
    string PipelineInput,
    string DefaultValue,
    string AcceptsWildcards,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<string> DescriptionParagraphs)
{
    public bool HasDefaultValue => !string.IsNullOrWhiteSpace(DefaultValue);

    public bool HasAliases => Aliases.Count > 0;

    public string AliasSummary => string.Join(", ", Aliases);
}

public sealed record HelpExample(
    string Title,
    IReadOnlyList<string> Introduction,
    string Code,
    IReadOnlyList<string> Remarks)
{
    public bool HasIntroduction => Introduction.Count > 0;

    public bool HasCode => !string.IsNullOrWhiteSpace(Code);

    public bool HasRemarks => Remarks.Count > 0;

    public bool HasRenderableContent =>
        !string.IsNullOrWhiteSpace(Title)
        || HasIntroduction
        || HasCode
        || HasRemarks;
}

public sealed record HelpLink(
    string Text,
    string? Uri)
{
    public bool HasUri => !string.IsNullOrWhiteSpace(Uri);

    public bool HasTextOnly => !HasUri && !string.IsNullOrWhiteSpace(Text);
}
