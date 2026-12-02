namespace PowerShellAnalyzer.Application.Models;

public sealed record HelpTopic(string Name, string Kind, string Source, string LookupName)
{
    public bool IsConcept => Kind == "Concept";
}

public static class PowerShellConceptTopics
{
    // Keep common reference entry points available when the SDK ships without a local help pack.
    public static IReadOnlyList<HelpTopic> Suggested { get; } = Array.AsReadOnly(new[]
    {
        "about_Aliases", "about_Arrays", "about_Automatic_Variables", "about_Classes", "about_Command_Precedence",
        "about_Comment_Based_Help", "about_Comparison_Operators", "about_Debuggers", "about_Functions",
        "about_Hash_Tables", "about_Jobs", "about_Modules", "about_Objects", "about_Operators",
        "about_Parameters", "about_Parsing", "about_Pipelines", "about_Profiles", "about_Providers",
        "about_Quoting_Rules", "about_Redirection", "about_Scopes", "about_Script_Blocks", "about_Splatting",
        "about_Try_Catch_Finally", "about_Variables"
    }.Select(static name => new HelpTopic(name, "Concept", "Microsoft Learn", name)).ToArray());

    public static string? GetReferenceUri(string name) => name.Length is > 6 and <= 86 &&
        name.StartsWith("about_", StringComparison.OrdinalIgnoreCase) && name[6..].All(static ch => char.IsAsciiLetterOrDigit(ch) || ch == '_')
        ? $"https://learn.microsoft.com/powershell/module/microsoft.powershell.core/about/{name.ToLowerInvariant()}"
        : null;

    public static HelpContent MissingLocalReference(string name, string uri) => new(name, name, name, null, "Concept", null,
        "This concept is not installed locally. Open Web Help for the online reference.", [], [], [], [], [], [], [], [], uri, string.Empty,
        IsPartialLocalHelp: true);
}
