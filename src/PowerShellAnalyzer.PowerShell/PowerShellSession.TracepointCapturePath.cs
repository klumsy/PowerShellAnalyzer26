using System.Globalization;
using System.Text;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private sealed record TracepointCapturePath(string Root, StoredDebuggerAccess[] Accesses)
    {
        public static TracepointCapturePath? Parse(string text)
        {
            if (text.Length == 0) return null;
            var offset = text[0] == '$' ? 1 : 0;
            var start = offset;
            if (offset < text.Length && text[offset] == '{')
            {
                // A braced variable may contain delimiters that are part of its name.
                offset++;
                while (offset < text.Length && text[offset] != '}')
                    offset += text[offset] == '`' && offset + 1 < text.Length ? 2 : 1;
                if (offset == text.Length) return null;
                offset++;
            }
            else
            {
                while (offset < text.Length && (IsIdentifierCharacter(text[offset]) || text[offset] is '?' or '^' or '$'))
                    offset++;
            }
            if (offset == start) return null;

            string root;
            var variable = text[..offset];
            if (!PowerShellScriptParseService.CanParseGuardedEditorSource(variable)) return null;
            try { root = NormalizeVariableBreakpointTarget(variable); }
            catch (ArgumentException) { return null; }
            if (root.Equals("PSItem", StringComparison.OrdinalIgnoreCase)) root = "_";

            var accesses = new List<StoredDebuggerAccess>();
            while (offset < text.Length)
            {
                switch (text[offset++])
                {
                    case '.':
                        var member = IsQuoteAhead() ? ReadQuoted() : ReadMember();
                        if (string.IsNullOrEmpty(member)) return null;
                        accesses.Add(StoredDebuggerAccess.ForMember(member));
                        break;
                    case '[':
                        SkipSpaces();
                        if (IsQuoteAhead())
                        {
                            if (ReadQuoted() is not { } key) return null;
                            accesses.Add(StoredDebuggerAccess.ForKey(key));
                        }
                        else
                        {
                            start = offset;
                            if (offset < text.Length && text[offset] == '-') offset++;
                            while (offset < text.Length && char.IsAsciiDigit(text[offset])) offset++;
                            if (!int.TryParse(text.AsSpan(start, offset - start), NumberStyles.AllowLeadingSign,
                                    CultureInfo.InvariantCulture, out var index)) return null;
                            accesses.Add(StoredDebuggerAccess.ForIndex(index));
                        }
                        SkipSpaces();
                        if (offset >= text.Length || text[offset++] != ']') return null;
                        break;
                    default:
                        return null;
                }
            }
            return new(root, accesses.ToArray());

            bool IsQuoteAhead() => offset < text.Length && text[offset] is '\'' or '"';

            void SkipSpaces()
            {
                while (offset < text.Length && text[offset] == ' ') offset++;
            }

            string ReadMember()
            {
                var position = offset;
                while (offset < text.Length && IsIdentifierCharacter(text[offset])) offset++;
                return text[position..offset];
            }

            string? ReadQuoted()
            {
                var quote = text[offset++];
                var value = new StringBuilder();
                while (offset < text.Length)
                {
                    var character = text[offset++];
                    if (character == quote)
                    {
                        if (offset >= text.Length || text[offset] != quote) return value.ToString();
                        offset++;
                    }
                    // A double-quoted capture is still literal. Require single quotes
                    // for a key containing PowerShell interpolation or escape characters.
                    else if (quote == '"' && character is '$' or '`') return null;
                    value.Append(character);
                }
                return null;
            }

            static bool IsIdentifierCharacter(char value) => char.IsLetterOrDigit(value) || value == '_';
        }

        public bool TryRead(object? root, out object? value)
        {
            value = root;
            foreach (var access in Accesses)
                if (!access.TryRead(value, out value)) return false;
            return true;
        }
    }
}
