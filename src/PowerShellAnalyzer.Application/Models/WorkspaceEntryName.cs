namespace PowerShellAnalyzer.Application.Models;

public static class WorkspaceEntryName
{
    public static bool IsPortable(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 255 || name[0] == ' ' || name[^1] is ' ' or '.' ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not (' ' or '.' or '_' or '-')))
        {
            return false;
        }

        var stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL") &&
            !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                char.IsAsciiDigit(stem[3]));
    }
}
