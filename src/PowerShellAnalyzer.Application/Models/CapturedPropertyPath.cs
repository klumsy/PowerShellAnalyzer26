using System.Globalization;
using System.Text;

namespace PowerShellAnalyzer.Application.Models;

// Snapshot addresses, not executable PowerShell expressions.
public static class CapturedPropertyPath
{
    public const string Root = "$";

    public static string Property(string parent, string name) => parent + "." +
        (name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') &&
            name.All(static c => char.IsLetterOrDigit(c) || c == '_') ? name : Quote(name));

    public static string Index(string parent, int index) =>
        parent + "[" + index.ToString(CultureInfo.InvariantCulture) + "]";

    public static string DictionaryKey(string parent, object? key, int index) => key is string text
        ? parent + "[" + Quote(text) + "]"
        // Non-string keys may have the same display text; use their captured entry position.
        : parent + "[key#" + index.ToString(CultureInfo.InvariantCulture) + "]";

    private static string Quote(string text)
    {
        var quoted = new StringBuilder("'");
        foreach (var c in text)
        {
            quoted.Append(c switch
            {
                '\'' => "''",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator =>
                    "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture),
                _ => c.ToString()
            });
        }
        return quoted.Append('\'').ToString();
    }
}
