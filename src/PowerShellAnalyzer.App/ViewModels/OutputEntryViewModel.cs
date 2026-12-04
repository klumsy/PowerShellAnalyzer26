using PowerShellAnalyzer.Application.Models;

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
    internal InspectorResultSource? ResultSource { get; init; }
    public RuntimeErrorSnapshot? RuntimeError { get; init; }

    public DateTimeOffset Timestamp { get; }

    public bool IsPlainConsoleText => string.Equals(Category, "console", StringComparison.Ordinal);

    private string TranscriptPrefix => Category switch
    {
        "warning" => "WARNING: ",
        "verbose" => "VERBOSE: ",
        "debug" => "DEBUG: ",
        _ => ""
    };

    public string TranscriptText => TranscriptPrefix + Text;
    internal int TranscriptTextLength => TranscriptPrefix.Length + Text.Length;

    public string DisplayText => $"[{Timestamp:HH:mm:ss}] {Category}: {Text}";
}
