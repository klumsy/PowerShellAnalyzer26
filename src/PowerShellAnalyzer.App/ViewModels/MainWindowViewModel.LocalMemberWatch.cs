using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool CanWatchCapturedLocalMember(RunspaceTabViewModel runspace, DebuggerVariableViewModel local,
        DebugCapturedLocalMember member) => GetCapturedMemberExpression(runspace, local, member) is not null;

    internal DebuggerWatchEntryViewModel? WatchCapturedLocalMember(RunspaceTabViewModel runspace,
        DebuggerVariableViewModel local, DebugCapturedLocalMember member, bool pin)
    {
        if (GetCapturedMemberExpression(runspace, local, member) is not { } expression)
            return null;

        // Match the literal expression exactly: dictionary keys need not be case insensitive.
        var entry = runspace.WatchEntries.FirstOrDefault(row => string.Equals(row.Expression, expression, StringComparison.Ordinal));
        if (entry is null)
        {
            entry = CreateCapturedWatch(runspace, expression, member.TypeName ?? string.Empty, member.Value, WatchContext.Capture(runspace));
            runspace.WatchEntries.Add(entry);
        }
        if (pin && !entry.IsPinned)
        {
            MarkWatchPinned(runspace, entry);
            SyncPinnedWatchEntries(runspace);
        }

        runspace.IsDebuggerWatchExpanded = true;
        if (pin) runspace.IsDebuggerPinnedWatchesExpanded = true;
        if (runspace.EditingWatchEntry is null) runspace.SelectWatchIfShown(entry);
        SetWatchStatus(runspace, pin ? $"Pinned watch: {expression}" : $"Watching {expression} from Locals.");
        return entry;
    }

    private string? GetCapturedMemberExpression(RunspaceTabViewModel runspace, DebuggerVariableViewModel local,
        DebugCapturedLocalMember member)
    {
        if (!ReferenceEquals(GetLocalWatchOwner(local), runspace) || runspace.IsPausedWatchActive ||
            runspace.SelectedCallStackFrame?.FrameInfo.HasVerifiedLocalScope != true ||
            local.Structure is not { } structure || member.WatchSuffix is not { Length: > 0 } suffix ||
            !ContainsMember(structure.Members, member)) return null;

        var expression = (local.Name.All(static c => char.IsLetterOrDigit(c) || c == '_') ? "$" + local.Name :
            "${" + local.Name.Replace("`", "``").Replace("{", "`{").Replace("}", "`}") + "}") + suffix;
        return expression.Length <= OwnedDebuggerWatchValue.ExpressionLimit ? expression : null;

        static bool ContainsMember(IReadOnlyList<DebugCapturedLocalMember> members, DebugCapturedLocalMember expected) =>
            members.Any(current => ReferenceEquals(current, expected) || ContainsMember(current.Children, expected));
    }
}
