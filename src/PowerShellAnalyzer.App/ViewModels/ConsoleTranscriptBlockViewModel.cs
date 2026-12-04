using System.Collections.ObjectModel;
using System.Collections.Specialized;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class ConsoleTranscriptBlockViewModel : ViewModelBase
{
    public ConsoleTranscriptBlockViewModel(string promptText, string commandText)
    {
        _promptText = promptText;
        _commandText = commandText;
        Entries.CollectionChanged += OnEntriesChanged;
    }

    public ObservableCollection<OutputEntryViewModel> Entries { get; } = [];
    internal long? ConsoleExecutionId { get; init; }
    private bool _hasCapturedOutput;
    public bool HasCapturedOutput
    {
        get => _hasCapturedOutput;
        internal set => SetProperty(ref _hasCapturedOutput, value);
    }

    private int _runtimeErrorCount;
    public bool HasRuntimeErrors => _runtimeErrorCount > 0;
    public string RuntimeErrorsLabel => $"Errors {_runtimeErrorCount}";

    internal RuntimeErrorSnapshot[] CaptureRuntimeErrors() => Entries.Select(entry => entry.RuntimeError).OfType<RuntimeErrorSnapshot>()
        .Take(RuntimeErrorSnapshot.CaptureLimit).ToArray();

    private string _promptText;

    public string PromptText
    {
        get => _promptText;
        set
        {
            if (SetProperty(ref _promptText, value))
            {
                OnPropertyChanged(nameof(InputDisplay));
                OnPropertyChanged(nameof(HeaderPreview));
            }
        }
    }

    private string _commandText;

    public string CommandText
    {
        get => _commandText;
        set
        {
            if (SetProperty(ref _commandText, value))
            {
                OnPropertyChanged(nameof(HasCommandText));
                OnPropertyChanged(nameof(InputDisplay));
                OnPropertyChanged(nameof(HeaderPreview));
            }
        }
    }

    private string? _completionPromptText;

    public string? CompletionPromptText
    {
        get => _completionPromptText;
        set
        {
            if (SetProperty(ref _completionPromptText, value))
            {
                OnPropertyChanged(nameof(HasCompletionPrompt));
            }
        }
    }

    private bool _isExpanded = true;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(ExpandGlyph));
            }
        }
    }

    public bool HasCommandText => !string.IsNullOrWhiteSpace(CommandText);

    public bool HasCompletionPrompt => !string.IsNullOrWhiteSpace(CompletionPromptText);

    private bool _isSelected;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(HeaderBorderBrush));
                OnPropertyChanged(nameof(HeaderBackground));
                OnPropertyChanged(nameof(HeaderForeground));
            }
        }
    }

    public string InputDisplay => HasCommandText ? $"{PromptText}{CommandText}" : PromptText;

    public string ExpandGlyph => IsExpanded ? "▾" : "▸";

    public string HeaderBackground => IsSelected ? "#11253E" : "#05070B";

    public string HeaderBorderBrush => IsSelected ? "#3B82F6" : "#334155";

    public string HeaderForeground => IsSelected ? "#F8FAFC" : "#E5E7EB";

    public string HeaderPreview
    {
        get
        {
            var preview = HasCommandText
                ? $"{PromptText}{GetFirstLine(CommandText)}"
                : PromptText;

            if (Entries.Count == 0)
            {
                return preview;
            }

            var suffix = Entries.Count == 1 ? "1 item" : $"{Entries.Count} items";
            return $"{preview} [{suffix}]";
        }
    }

    public string OutputTranscriptText =>
        string.Join(Environment.NewLine, Entries.Select(static entry => entry.TranscriptText).Where(static text => !string.IsNullOrEmpty(text)));

    private static string GetFirstLine(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var line = value
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', 2, StringSplitOptions.None)[0]
            .Trim();

        return line.Length <= 120 ? line : $"{line[..117]}...";
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var count = e.Action == NotifyCollectionChangedAction.Reset ? Entries.Count(entry => entry.RuntimeError is not null) :
            _runtimeErrorCount + Count(e.NewItems) - Count(e.OldItems);
        if (count != _runtimeErrorCount)
        {
            _runtimeErrorCount = count;
            OnPropertyChanged(nameof(HasRuntimeErrors));
            OnPropertyChanged(nameof(RuntimeErrorsLabel));
        }
        OnPropertyChanged(nameof(HeaderPreview));
        OnPropertyChanged(nameof(OutputTranscriptText));

        static int Count(System.Collections.IList? items) =>
            items?.OfType<OutputEntryViewModel>().Count(entry => entry.RuntimeError is not null) ?? 0;
    }
}
