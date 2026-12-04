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
    public string? SourceHelpFile { get; init; }
}

public sealed record SourceHelpRequest(string Text, string SourceName, string Query, int CommandOffset,
    DotSourcedDefinitionRequest? Workspace = null);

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
    public IReadOnlyList<HelpExampleBlock>? OnlineBlocks { get; init; }

    public string DisplayTitle
    {
        get
        {
            var title = Title.AsSpan().Trim();
            if (title.Length < 2 || title[0] != '-' || title[^1] != '-')
                return Title;

            var label = title.Trim('-').Trim();
            const string example = "EXAMPLE ";
            var number = label.StartsWith(example, StringComparison.OrdinalIgnoreCase) ? label[example.Length..].Trim() : default;
            return !number.IsEmpty && number.IndexOfAnyExcept("0123456789") < 0 ? $"Example {number.ToString()}" : Title;
        }
    }

    public IEnumerable<string> DisplayIntroduction =>
        Introduction.Where(paragraph => !string.IsNullOrWhiteSpace(paragraph) && paragraph.Trim() is not ("PS >" or "PS>"));

    public IEnumerable<HelpExampleBlock> DisplayBlocks => OnlineBlocks ??
        [
            .. DisplayIntroduction.Select(text => new HelpExampleBlock(HelpExampleBlockKind.Explanation, text)),
            .. HasCode ? new[] { new HelpExampleBlock(HelpExampleBlockKind.PowerShell, Code) } : [],
            .. Remarks.Where(text => !string.IsNullOrWhiteSpace(text)).Select(text => new HelpExampleBlock(HelpExampleBlockKind.Explanation, text))
        ];

    public bool HasCode => !string.IsNullOrWhiteSpace(Code);

    public bool HasRenderableContent => OnlineBlocks?.Count > 0 || HasCode || DisplayIntroduction.Any() ||
        Remarks.Any(text => !string.IsNullOrWhiteSpace(text));
}

public enum HelpExampleBlockKind { Explanation, PowerShell, Output, Listing }

public sealed record HelpExampleBlock(HelpExampleBlockKind Kind, string Text)
{
    public bool IsExplanation => Kind == HelpExampleBlockKind.Explanation;
    public bool IsPreformatted => !IsExplanation;
    public string Label => Kind switch
    {
        HelpExampleBlockKind.PowerShell => "PowerShell",
        HelpExampleBlockKind.Output => "Output",
        HelpExampleBlockKind.Listing => "Listing",
        _ => string.Empty
    };
}

public sealed record HelpLink(
    string Text,
    string? Uri)
{
    public bool HasUri => System.Uri.TryCreate(Uri, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    public bool HasTextOnly => !HasUri && !string.IsNullOrWhiteSpace(Text);

    public string? TopicQuery
    {
        get
        {
            var text = Text.Trim();
            if (text.Length is 0 or > 256) return null;
            var parts = text.Split('\\');
            if (parts.Length > 2 || parts.Length == 2 && (parts[0].Length == 0 || !char.IsAsciiLetterOrDigit(parts[0][0]) ||
                !parts[0].All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')))
                return null;

            var name = parts[^1];
            if (parts.Length == 1 && name.StartsWith("about_", StringComparison.OrdinalIgnoreCase) &&
                name.Length > 6 && name.AsSpan(6).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_") < 0)
                return text;

            var hyphen = name.IndexOf('-');
            return hyphen > 0 && hyphen < name.Length - 1 && char.IsAsciiLetter(name[0]) &&
                   name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-')
                ? text : null;
        }
    }

    public bool HasLocalTopic => TopicQuery is not null;
    public bool HasPlainText => HasTextOnly && !HasLocalTopic;
    public string WebLabel => HasLocalTopic ? "Web" : string.IsNullOrWhiteSpace(Text) ? "Open Link" : Text;
}
