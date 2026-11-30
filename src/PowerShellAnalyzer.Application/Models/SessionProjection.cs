using System.Collections.ObjectModel;
using System.Text;

namespace PowerShellAnalyzer.Application.Models;

public sealed class SessionProjection
{
    private readonly StringBuilder _consoleBuilder = new();
    private readonly List<string> _errors = [];
    private readonly List<object?> _outputObjects = [];
    private readonly ProgressActivityTracker _progress = new();

    public ObservableCollection<SessionEvent> Events { get; } = [];

    public string ConsoleText => _consoleBuilder.ToString();

    public IReadOnlyList<string> Errors => _errors;

    public IReadOnlyList<object?> OutputObjects => _outputObjects;

    public ProgressUpdate? LastProgress => _progress.Current;

    public void Apply(SessionEvent sessionEvent)
    {
        Events.Add(sessionEvent);

        switch (sessionEvent)
        {
            case OutputReceivedEvent output:
                _outputObjects.Add(output.Value);
                break;
            case ConsoleTextReceivedEvent consoleText:
                if (!string.IsNullOrEmpty(consoleText.Text))
                {
                    _consoleBuilder.AppendLine(consoleText.Text);
                }

                break;
            case ErrorReceivedEvent error:
                _errors.Add(error.Text);
                _consoleBuilder.AppendLine(error.Text);
                break;
            case WarningReceivedEvent warning:
                _consoleBuilder.AppendLine(warning.Text);
                break;
            case VerboseReceivedEvent verbose:
                _consoleBuilder.AppendLine(verbose.Text);
                break;
            case DebugReceivedEvent debug:
                _consoleBuilder.AppendLine(debug.Text);
                break;
            case InformationReceivedEvent information:
                _consoleBuilder.AppendLine(information.Text);
                break;
            case ProgressUpdatedEvent progress:
                _progress.Apply(progress.Progress);
                break;
            case ExecutionStartedEvent or ExecutionCompletedEvent:
                _progress.Clear();
                break;
        }
    }
}
