namespace PowerShellAnalyzer.App.ViewModels;

public sealed class OutputEntryViewModel
{
    public OutputEntryViewModel(
        string category,
        string text,
        object? rawValue,
        DateTimeOffset timestamp)
    {
        Category = category;
        Text = text;
        RawValue = rawValue;
        Timestamp = timestamp;
    }

    public string Category { get; }

    public string Text { get; }

    public object? RawValue { get; }

    public DateTimeOffset Timestamp { get; }

    public bool IsPlainConsoleText => string.Equals(Category, "console", StringComparison.Ordinal);

    public string TranscriptText => Category switch
    {
        "warning" => $"WARNING: {Text}",
        "verbose" => $"VERBOSE: {Text}",
        "debug" => $"DEBUG: {Text}",
        "info" => Text,
        _ => Text
    };

    public string DisplayText => $"[{Timestamp:HH:mm:ss}] {Category}: {Text}";
}
