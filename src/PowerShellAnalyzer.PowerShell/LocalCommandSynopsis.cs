using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Xml;
using System.Xml.Linq;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class LocalCommandSynopsis(
    string name, string? helpFile, string? moduleName, string? moduleDirectory,
    string? assemblyDirectory = null, ScriptBlock? functionBody = null)
{
    private static readonly XNamespace Command = "http://schemas.microsoft.com/maml/dev/command/2004/10";
    private static readonly XNamespace Maml = "http://schemas.microsoft.com/maml/2004/10";

    public static LocalCommandSynopsis? Capture(CommandInfo? command) => command switch
    {
        FunctionInfo function => new(function.Name, function.HelpFile, function.Module?.Name,
            function.Module?.ModuleBase, functionBody: function.ScriptBlock),
        CmdletInfo cmdlet => new(cmdlet.Name, cmdlet.HelpFile, cmdlet.Module?.Name, cmdlet.Module?.ModuleBase,
            assemblyDirectory: Path.GetDirectoryName(cmdlet.ImplementingType.Assembly.Location)),
        _ => null
    };

    public string? Read(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Read authored help directly. Get-Help can follow remote/forwarded help and
        // produce generated syntax when there is no synopsis.
        var (help, scriptDirectory) = functionBody is null ? (null, null) : ReadCommentHelp(functionBody);
        return ReadMaml(string.IsNullOrWhiteSpace(help?.MamlHelpFile) ? helpFile : help.MamlHelpFile, name,
                [scriptDirectory, moduleDirectory, assemblyDirectory], cancellationToken)
            ?? Clean(help?.Synopsis)
            ?? (moduleName is null ? null : ReadMaml($"{moduleName}-Help.xml", name, [moduleDirectory], cancellationToken));
    }

    private static (CommentHelpInfo?, string?) ReadCommentHelp(ScriptBlock scriptBlock)
    {
        CommentHelpInfo? help = null;
        string? scriptDirectory = null;
        // ToString returns source without forcing a lazy AST to parse.
        if (CommandSignatureContext.CanParseWithoutDiscovery(scriptBlock.ToString()))
        {
            DynamicKeyword.Push();
            try
            {
                var body = scriptBlock.Ast;
                scriptDirectory = Path.GetDirectoryName(body.Extent.File);
                var root = body;
                while (root.Parent is { } parent)
                {
                    root = parent;
                }

                // The SDK also re-tokenizes the root when reading comment help.
                if (CommandSignatureContext.CanParseWithoutDiscovery(root.Extent.Text))
                {
                    help = body switch
                    {
                        FunctionDefinitionAst definition => definition.GetHelpContent(),
                        ScriptBlockAst { Parent: FunctionDefinitionAst definition } => definition.GetHelpContent(),
                        ScriptBlockAst script => script.GetHelpContent(),
                        _ => null
                    };
                }
            }
            finally
            {
                DynamicKeyword.Pop();
            }
        }

        return (help, scriptDirectory);
    }

    private static string? ReadMaml(string? file, string name, string?[] directories, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            return null;
        }

        foreach (var path in HelpPaths(file, directories).Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsLocalPath(path) || !File.Exists(path))
            {
                continue;
            }

            try
            {
                using var stream = File.OpenRead(path);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 16 * 1024 * 1024
                });
                var details = XDocument.Load(reader).Root?.Elements(Command + "command")
                    .Select(element => element.Element(Command + "details"))
                    .FirstOrDefault(element => string.Equals(element?.Element(Command + "name")?.Value.Trim(),
                        name, StringComparison.OrdinalIgnoreCase));
                if (details?.Element(Maml + "description") is { } description &&
                    Clean(string.Join("\n", description.Elements(Maml + "para").Select(para => para.Value.Trim()))) is { } synopsis)
                {
                    return synopsis;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException)
            {
                // Missing, inaccessible, or invalid local help is equivalent to no help.
            }
        }

        return null;
    }

    private static IEnumerable<string> HelpPaths(string file, IEnumerable<string?> directories)
    {
        if (Path.IsPathFullyQualified(file))
        {
            yield return file;
            yield break;
        }

        // Only resolve relative help filenames next to their owning assembly/script or module.
        if (file is "." or ".." || file.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
        {
            yield break;
        }

        foreach (var directory in directories)
        {
            if (directory is null || !IsLocalPath(directory))
            {
                continue;
            }

            for (var culture = CultureInfo.CurrentUICulture; !string.IsNullOrEmpty(culture.Name); culture = culture.Parent)
            {
                yield return Path.Combine(directory, culture.Name, file);
            }
            yield return Path.Combine(directory, "en-US", file);
            yield return Path.Combine(directory, "en-us", file);
            yield return Path.Combine(directory, file);
        }
    }

    private static bool IsLocalPath(string path) => Path.IsPathFullyQualified(path) &&
        !path.StartsWith("//", StringComparison.Ordinal) && !path.StartsWith(@"\\", StringComparison.Ordinal);

    private static string? Clean(string? synopsis) => string.IsNullOrWhiteSpace(synopsis) ? null : synopsis.Trim();
}
