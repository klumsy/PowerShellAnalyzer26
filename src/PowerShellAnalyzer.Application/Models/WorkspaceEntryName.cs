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

        return !IsDeviceName(name);
    }

    public static bool CanImport(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 255 || name[0] == ' ' || name[^1] is ' ' or '.' ||
            name.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*']) >= 0 ||
            name.Any(char.IsControl) || IsDeviceName(name))
            return false;
        for (var i = 0; i < name.Length; i++)
        {
            if (!char.IsSurrogate(name[i])) continue;
            if (i + 1 == name.Length || !char.IsSurrogatePair(name[i], name[i + 1])) return false;
            i++;
        }
        return true;
    }

    private static bool IsDeviceName(string name)
    {
        var stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                (char.IsAsciiDigit(stem[3]) || stem[3] is '\u00B9' or '\u00B2' or '\u00B3');
    }
}
