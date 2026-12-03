namespace PowerShellAnalyzer.Application.Models;

public static class ResultTableColumn
{
    public const string OutputClassKey = "Type";
    public const string GroupByOutputClass = "(Type)";
    public const string NoGrouping = "(None)";
    private const char PropertyEscape = '\0';
    private const string PropertyLabelPrefix = "Property: ";

    // Keep existing ordinary keys and make reserved keys and the escape itself reversible.
    public static string PropertyKey(string name) =>
        name is OutputClassKey or GroupByOutputClass or NoGrouping || name.StartsWith(PropertyEscape)
            ? PropertyEscape + name
            : name;

    public static string? PropertyName(string key) => key is OutputClassKey or GroupByOutputClass or NoGrouping
        ? null : key.StartsWith(PropertyEscape) ? key[1..] : key;

    public static string Label(string key, bool compact = false)
    {
        if (key is OutputClassKey or GroupByOutputClass) return compact ? "Class" : "Output class";
        if (key == NoGrouping) return "None";

        var name = key.StartsWith(PropertyEscape) ? key[1..] : key;
        return name is "Output class" or "Class" or "None" || name.StartsWith(PropertyLabelPrefix, StringComparison.Ordinal)
            ? PropertyLabelPrefix + name
            : name;
    }
}
