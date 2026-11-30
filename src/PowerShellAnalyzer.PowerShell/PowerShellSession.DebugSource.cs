using System.Management.Automation;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private ExternalScriptInfo CaptureVerifiedDebugSource(string path, string expectedText)
    {
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var fullPath = Path.GetFullPath(path);
            // The SDK's public search overload prefers patterns for path arguments and
            // treats an escaped pattern without wildcards as a literal with backticks.
            // If needed, obtain a candidate with one-character wildcards, then require
            // the exact path. Ambiguous searches fail closed instead of running a sibling.
            var lookupPath = string.Concat(fullPath.Select(static character => character is '[' or ']' or '*' or '?' or '`'
                ? '?' : character));
            var source = _runspace.SessionStateProxy.InvokeCommand
                .GetCommands(lookupPath, CommandTypes.ExternalScript, nameIsPattern: false)
                .OfType<ExternalScriptInfo>()
                .FirstOrDefault(candidate => string.Equals(candidate.Path, fullPath, comparison));
            if (source is null)
            {
                throw new DebugSourceVerificationException($"Debug not started: '{Path.GetFileName(path)}' is no longer available.");
            }

            // Reading ScriptContents pins the text on this descriptor. Native invocation of
            // the same ExternalScriptInfo retains file identity, authorization, and #requires.
            if (!string.Equals(source.ScriptContents, expectedText, StringComparison.Ordinal))
            {
                throw new DebugSourceVerificationException(
                    $"Debug not started: '{Path.GetFileName(path)}' changed on disk. Use File > Revert to Saved, then retry.");
            }

            return source;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CommandNotFoundException)
        {
            throw CannotReadDebugSource(path, error);
        }
    }

    private static FileStream OpenDebugSourceLease(string path)
    {
        try
        {
            // Windows signature policy can read this path again. Prevent write/replacement
            // until the engine reaches its first real sequence point, not for the paused run.
            return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw CannotReadDebugSource(path, error);
        }
    }

    private static DebugSourceVerificationException CannotReadDebugSource(string path, Exception error) =>
        new($"Debug not started: could not verify '{Path.GetFileName(path)}'. {error.Message}");

    private sealed class DebugSourceVerificationException(string message) : Exception(message);
}
