using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.XPath;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public static class XmlElementQuery
{
    public const int MaxQueryLength = 256;
    private const int MaxCharacters = 2 * 1024 * 1024;
    private const int MaxMatches = 256;
    private const string NcName = @"[\p{L}_][\p{L}\p{M}\p{Nd}_.-]*";
    private const string QName = NcName + "(?::" + NcName + ")?";
    private const string Node = "(?:" + NcName + @"(?::(?:" + NcName + @"|\*))?|\*)";
    private const string Literal = "(?:'[^'\\r\\n]*'|\"[^\"\\r\\n]*\"|-?[0-9]{1,18}(?:\\.[0-9]{1,9})?)";
    private const string Predicate = @"\[\s*(?:[1-9][0-9]{0,8}|@" + QName + @"(?:\s*(?:=|!=|<=|>=|<|>)\s*" + Literal + @")?)\s*\]";
    private const string Step = Node + "(?:" + Predicate + ")*";
    private static readonly Regex Path = new(@"\A(?:\.?//|\.?/)?" + Step + "(?:/" + Step + @")*\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static bool IsAvailable(XmlPresentationResult? preview) => preview is
        { IsWellFormed: true, IsOutlineLimited: false, Text.Length: <= MaxCharacters, Elements.Count: > 0 and <= 4096 };

    public static XmlElementQueryResult Find(XmlPresentationResult preview, string query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsAvailable(preview)) return Failure("XPath needs a complete, indexed XML preview.");
        if (query.Length > MaxQueryLength) return Failure($"Enter at most {MaxQueryLength} characters.");
        query = query.Trim();
        if (query.Length == 0 || !Path.IsMatch(query))
            return Failure("Use an element path with an optional leading //, wildcards, positions, or simple attribute predicates.");

        using var input = new StringReader(preview.Text);
        var level = preview.IsFragment ? ConformanceLevel.Fragment : ConformanceLevel.Document;
        using var reader = XmlReader.Create(input, XmlPresentationService.CreateReaderSettings(level, MaxCharacters));
        XPathNavigator root;
        try
        {
            root = new XPathDocument(reader, XmlSpace.Preserve).CreateNavigator();
        }
        catch (XmlException)
        {
            return Failure("XPath cannot read this captured XML.");
        }

        var nodes = root.Select("//*");
        var indexed = new List<XPathNavigator>(preview.Elements.Count);
        var namespaces = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        while (nodes.MoveNext())
        {
            token.ThrowIfCancellationRequested();
            if (nodes.Current is not { } element || indexed.Count >= preview.Elements.Count ||
                element.Name != preview.Elements[indexed.Count].Name)
                return Failure("XML element locations are unavailable.");
            indexed.Add(element.Clone());
            foreach (var (prefix, uri) in element.GetNamespacesInScope(XmlNamespaceScope.Local)) ObservePrefix(prefix, uri);
        }
        if (indexed.Count != preview.Elements.Count) return Failure("XML element locations are unavailable.");

        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        var manager = new XmlNamespaceManager(root.NameTable);
        foreach (var (prefix, uris) in namespaces)
        {
            // Keep unambiguous document prefixes. Give default and rebound namespaces separate aliases.
            if (prefix.Length > 0 && uris.Count == 1) Add(prefix, uris.Min!);
            else
            {
                var suffix = 0;
                var basis = prefix.Length == 0 ? "_" : prefix;
                foreach (var uri in uris)
                {
                    string alias;
                    do { alias = suffix++ == 0 ? basis : $"{basis}{suffix - 1}"; }
                    while (namespaces.ContainsKey(alias) || bindings.ContainsKey(alias));
                    Add(alias, uri);
                }
            }
        }

        var namespaceHint = bindings.Count == 0 ? string.Empty : "Namespaces: " + string.Join("; ", bindings.Take(12)
            .Select(pair => $"{Shorten(pair.Key)} = {Shorten(pair.Value)}")) + (bindings.Count > 12 ? "; first 12 shown" : "");
        try
        {
            var matches = new List<XmlElementSpan>();
            var found = root.Select(query, manager);
            var cursor = 0;
            while (found.MoveNext())
            {
                token.ThrowIfCancellationRequested();
                if (matches.Count == MaxMatches) return new(matches.AsReadOnly(), true, namespaceHint, null);
                // Location paths return document order. Compare exact positions in the same detached tree.
                while (cursor < indexed.Count && !indexed[cursor].IsSamePosition(found.Current!)) cursor++;
                if (cursor == indexed.Count) return Failure("XML element locations are unavailable.");
                matches.Add(preview.Elements[cursor++]);
            }
            return new(matches.AsReadOnly(), false, namespaceHint, null);
        }
        catch (XPathException error)
        {
            return new([], false, namespaceHint, error.Message);
        }

        void ObservePrefix(string prefix, string uri)
        {
            if (uri.Length == 0 || prefix is "xml" or "xmlns") return;
            if (!namespaces.TryGetValue(prefix, out var uris)) namespaces.Add(prefix, uris = new(StringComparer.Ordinal));
            uris.Add(uri);
        }

        void Add(string prefix, string uri)
        {
            manager.AddNamespace(prefix, uri);
            bindings.Add(prefix, uri);
        }
    }

    private static XmlElementQueryResult Failure(string error) => new([], false, "", error);
    private static string Shorten(string value) => value.Length <= 120 ? value : value[..120] + "...";
}

public sealed record XmlElementQueryResult(IReadOnlyList<XmlElementSpan> Matches, bool IsLimited, string NamespaceHint, string? Error);
