namespace PowerShellAnalyzer.Application.Models;

public sealed record RunspaceStartupProfile(Guid Revision, bool Enabled, string ScriptText)
{
    public const int MaximumScriptLength = 32768;
    public static RunspaceStartupProfile Default { get; } = new(Guid.Empty, false, """
        function Prompt {
            'PSA26>'
        }
        """);
}
