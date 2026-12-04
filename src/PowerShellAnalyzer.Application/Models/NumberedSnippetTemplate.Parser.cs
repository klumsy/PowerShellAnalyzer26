using System.Globalization;
using System.Text;

namespace PowerShellAnalyzer.Application.Models;

public static partial class NumberedSnippetTemplate
{
    private sealed record Token(string Text, int? Number = null, NumberedSnippetTransform? Transform = null, string? TransformSource = null);

    private sealed class Parser(string template, NumberedSnippetContext? context)
    {
        private readonly SortedSet<int> _numbers = [];
        private readonly HashSet<int> _editable = [];
        private readonly Dictionary<int, List<Token>> _defaults = [];
        private readonly Dictionary<int, string[]> _choices = [];
        private readonly Dictionary<int, string> _resolved = [];
        private readonly HashSet<int> _resolving = [];
        private readonly List<int> _order = [];
        private int _index;
        private int _occurrences;
        private bool _hasFinal;
        public string? Error { get; private set; }

        internal NumberedSnippetLayout? Parse()
        {
            if (ReadBody(0) is not { } root) return null;
            foreach (var number in _numbers)
            {
                if (!_editable.Contains(number))
                {
                    Error = $"A transform of tab stop {number} needs a separate editable occurrence.";
                    return null;
                }
            }
            foreach (var number in _numbers)
                if (!Resolve(number)) return null;

            var expanded = new StringBuilder();
            var fields = new List<NumberedSnippetField>();
            var primaries = new HashSet<int>();
            int? final = null;
            var beforeFinal = 0;
            var finalParent = -1;
            if (!Emit(root, -1)) return null;
            var text = expanded.ToString();
            if (fields.Count == 0 && string.IsNullOrWhiteSpace(text))
            {
                Error = "Add PowerShell text or an editable field.";
                return null;
            }
            return new(text, fields, final ?? text.Length, final is null ? fields.Count : beforeFinal)
            { FinalParentIndex = finalParent, UpdateOrder = _order.ToArray() };

            bool Emit(List<Token> body, int parent)
            {
                foreach (var token in body)
                {
                    if (token.Number is not { } number)
                    {
                        if (!Append(expanded, token.Text)) return false;
                    }
                    else if (number == 0)
                    {
                        final = expanded.Length;
                        beforeFinal = fields.Count;
                        finalParent = parent;
                    }
                    else
                    {
                        if (fields.Count == 64) return Fail("Use at most 12 distinct fields and 64 occurrences.");
                        var start = expanded.Length;
                        var ordinal = fields.Count;
                        var choices = token.Transform is null ? _choices.GetValueOrDefault(number) : null;
                        fields.Add(new(number, start, "", choices, token.Transform, parent));
                        if (token.Transform is null && primaries.Add(number) && _defaults.TryGetValue(number, out var nested))
                        {
                            if (!Emit(nested, ordinal)) return false;
                        }
                        else if (!RenderValue(token, expanded)) return false;
                        fields[ordinal] = fields[ordinal] with { Text = expanded.ToString(start, expanded.Length - start) };
                    }
                }
                return true;
            }
        }

        private List<Token>? ReadBody(int depth)
        {
            if (depth > 12)
            {
                Error = "Use at most 12 levels of nested defaults.";
                return null;
            }
            var body = new List<Token>();
            var literal = new StringBuilder();
            while (_index < template.Length && (depth == 0 || template[_index] != '}'))
            {
                var offset = _index;
                var ch = template[_index++];
                if (ch == '\\' && _index < template.Length && IsEscapable(template[_index]))
                    literal.Append(template[_index++]);
                else if (ch != '$' || _index == template.Length || !(template[_index] is '{' or '_' || char.IsAsciiLetterOrDigit(template[_index])))
                    literal.Append(ch);
                else
                {
                    var braced = template[_index] == '{';
                    if (braced) _index++;
                    var start = _index;
                    while (_index < template.Length && char.IsAsciiDigit(template[_index])) _index++;
                    if (_index == start)
                    {
                        if (!TryReadVariable(template, ref _index, braced, context, offset, out var value, out var error))
                        {
                            Error = error;
                            return null;
                        }
                        literal.Append(value);
                    }
                    else
                    {
                        if (!int.TryParse(template.AsSpan(start, _index - start), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number > 999)
                        {
                            Error = "Use tab-stop numbers from 0 to 999.";
                            return null;
                        }
                        if (ReadField(number, braced, depth) is not { } field) return null;
                        Flush();
                        body.Add(field);
                    }
                }
                if (literal.Length > MaximumExpansion)
                {
                    Error = ExpansionError;
                    return null;
                }
            }
            Flush();
            return body;

            void Flush()
            {
                if (literal.Length == 0) return;
                body.Add(new(literal.ToString()));
                literal.Clear();
            }
        }

        private Token? ReadField(int number, bool braced, int depth)
        {
            if (number == 0)
            {
                if (_hasFinal) return Invalid("Use only one $0 final cursor position.");
                _hasFinal = true;
            }
            else if (++_occurrences > 64 || (_numbers.Add(number) && _numbers.Count > 12))
                return Invalid("Use at most 12 distinct fields and 64 occurrences.");

            NumberedSnippetTransform? transform = null;
            string? transformSource = null;
            if (braced)
            {
                if (number != 0 && _index < template.Length)
                {
                    switch (template[_index])
                    {
                        case ':':
                            _index++;
                            if (ReadBody(depth + 1) is not { } body) return null;
                            if (_choices.ContainsKey(number) || _defaults.TryGetValue(number, out var old) && !SameBody(old, body))
                                return Invalid($"Tab stop {number} has conflicting defaults.");
                            _defaults[number] = body;
                            break;
                        case '|':
                            _index++;
                            if (!TryReadChoices(template, ref _index, out var choices))
                                return Invalid("Use up to 24 single-line choices, each up to 256 characters, and close the list with |}.");
                            if (_defaults.ContainsKey(number) || _choices.TryGetValue(number, out var previous) && !choices.SequenceEqual(previous))
                                return Invalid($"Tab stop {number} has conflicting defaults or choices.");
                            _choices[number] = choices;
                            break;
                        case '/':
                            var start = _index;
                            if (!NumberedSnippetTransform.TryRead(template, ref _index, out transform, out var error))
                                return Invalid(error ?? NumberedSnippetTransform.ExpansionError);
                            transformSource = template[start.._index];
                            break;
                    }
                }
                if (_index == template.Length || template[_index++] != '}')
                    return Invalid("Use a numbered field, default, choice list, transform, or $0.");
            }
            if (transform is null && number != 0) _editable.Add(number);
            return new("", number, transform, transformSource);
        }

        private bool Resolve(int number)
        {
            if (_resolved.ContainsKey(number)) return true;
            if (!_resolving.Add(number)) return Fail($"Nested tab-stop defaults contain a cycle through field {number}.");
            var value = new StringBuilder();
            if (_choices.TryGetValue(number, out var choices)) value.Append(choices[0]);
            else if (_defaults.TryGetValue(number, out var body))
            {
                foreach (var token in body)
                {
                    if (token.Number is > 0 and var dependency && !Resolve(dependency)) return false;
                    if (!RenderValue(token, value)) return false;
                }
            }
            _resolving.Remove(number);
            _resolved.Add(number, value.ToString());
            _order.Add(number);
            return true;
        }

        private bool RenderValue(Token token, StringBuilder output)
        {
            var value = token.Number is > 0 and var number ? _resolved[number] : token.Text;
            if (token.Transform is { } transform && !transform.TryApply(value, out value))
                return Fail(NumberedSnippetTransform.ExpansionError);
            return Append(output, value);
        }

        private bool Append(StringBuilder buffer, string value)
        {
            if (value.Length > MaximumExpansion - buffer.Length) return Fail(ExpansionError);
            buffer.Append(value);
            return true;
        }

        private bool Fail(string message)
        {
            Error = message;
            return false;
        }

        private Token? Invalid(string message)
        {
            Error = message;
            return null;
        }

        private static bool SameBody(List<Token> left, List<Token> right) => left.Count == right.Count &&
            left.Zip(right).All(pair => pair.First.Number == pair.Second.Number && pair.First.Text == pair.Second.Text &&
                pair.First.TransformSource == pair.Second.TransformSource);
    }
}
