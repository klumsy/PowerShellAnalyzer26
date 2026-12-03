using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal sealed partial class WorkspaceModuleExports
{
    internal sealed record Requirement(string Path, Version? Exact, Version? Minimum, Version? Maximum, Guid? Guid)
    {
        internal bool IsName => WorkspaceNamedModuleLookup.IsName(Path);
        internal bool HasModuleSpecification => Exact is not null || Minimum is not null || Maximum is not null || Guid is not null;
        internal bool UsesCurrentDirectory => !IsName && !System.IO.Path.IsPathFullyQualified(Path);
        internal bool UsingUsesCurrentDirectory => HasModuleSpecification && UsesCurrentDirectory;
        internal bool IsExplicitScriptFile => Path.AsSpan().IndexOfAny('/', '\\') >= 0 &&
            (Path.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) || Path.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase));

        internal bool MatchesVersion(Version version) => (Exact is null || version == Exact) &&
            (Minimum is null || version >= Minimum) && (Maximum is null || version <= Maximum);

        internal bool Matches(ModuleIdentity module) => MatchesVersion(module.Version) &&
            (Guid is null || module.Guid == Guid);
    }

    private static string? ResolveRequirementPath(string workspace, string? directory, string value)
    {
        if (value.Length is <= 0 or > 4096) return null;
        // The engine's path-based module requirements do not use literal path semantics.
        if (Path.IsPathFullyQualified(value))
        {
            return DiskSiblingSource.NormalizeLocalPath(value) is { } path && !HasPathPatternCharacters(path) && IsInside(workspace, path) &&
                Path.GetRelativePath(workspace, path).Replace('\\', '/') is { } relative && LocalPath.IsMatch(relative)
                ? path : null;
        }

        if (directory is null) return null;
        var local = value.Replace('\\', '/');
        if (local.StartsWith("./", StringComparison.Ordinal)) local = local[2..];
        else if (!local.Contains('/')) return null; // Bare names can bind via PSModulePath.
        return ResolvePath(workspace, directory, local) is { } resolved && !HasPathPatternCharacters(resolved) ? resolved : null;
    }

    private static bool HasPathPatternCharacters(string path) => path.IndexOfAny(['[', ']', '*', '?', '`']) >= 0;

    internal static Requirement[]? ReadRequirements(ExpressionAst value)
    {
        var result = new List<Requirement>();
        return Read(value, depth: 0) ? result.ToArray() : null;

        bool Read(ExpressionAst expression, int depth)
        {
            if (depth > MaximumScriptDepth) return false;
            switch (expression)
            {
                case ArrayLiteralAst list:
                    return list.Elements.All(child => Read(child, depth + 1));
                case ArrayExpressionAst array:
                    return array.SubExpression.Traps is null or { Count: 0 } && array.SubExpression.Statements.All(statement =>
                        GetExpression(statement) is { } child && Read(child, depth + 1));
                case StringConstantExpressionAst literal when result.Count < MaximumNestedModules:
                    result.Add(new(literal.Value, null, null, null, null));
                    return true;
                case HashtableAst table when result.Count < MaximumNestedModules && ReadModuleSpecification(table) is { } spec:
                    result.Add(spec);
                    return true;
                default:
                    return false;
            }
        }
    }

    private static Requirement? ReadModuleSpecification(HashtableAst table)
    {
        var keys = new HashSet<string>(Names);
        string? path = null;
        Version? exact = null, minimum = null, maximum = null;
        Guid? guid = null;
        foreach (var (key, statement) in table.KeyValuePairs)
        {
            if (key is not StringConstantExpressionAst name || !keys.Add(name.Value) ||
                GetExpression(statement) is not StringConstantExpressionAst value)
                return null;

            if (Names.Equals(name.Value, "ModuleName")) path = value.Value;
            else if (Names.Equals(name.Value, "GUID") && Guid.TryParse(value.Value, out var id)) guid = id;
            else if (Names.Equals(name.Value, "RequiredVersion") && ReadVersion(value) is { } exactVersion) exact = exactVersion;
            else if (Names.Equals(name.Value, "ModuleVersion") && ReadVersion(value) is { } minVersion) minimum = minVersion;
            else if (Names.Equals(name.Value, "MaximumVersion") && ReadVersion(value) is { } maxVersion) maximum = maxVersion;
            else return null;
        }

        if (path is null || exact is null && minimum is null && maximum is null ||
            exact is not null && (minimum is not null || maximum is not null) ||
            minimum is not null && maximum is not null && minimum > maximum)
            return null;
        return new(path, exact, minimum, maximum, guid);
    }

    private static Version? ReadVersion(ExpressionAst value) =>
        value is StringConstantExpressionAst { Value.Length: > 0 and <= 48 } literal &&
        literal.Value.All(ch => char.IsAsciiDigit(ch) || ch == '.') && Version.TryParse(literal.Value, out var version)
            ? version : null;
}
