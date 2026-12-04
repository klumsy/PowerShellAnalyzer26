using System.Globalization;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<HelpContent?> GetSourceHelpAsync(SourceHelpRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var workspace = request.Workspace;
            if (workspace is not null && (workspace.Caller.Text != request.Text || workspace.CaretOffset != request.CommandOffset))
                return null;
            var source = workspace is null ? request.Text : PowerShellScriptParseService.MaskWorkspaceModulePreamble(request.Text);
            if (source.Length > 131_072 || PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out _) is not { } script ||
                script.Find(node => node is CommandAst { InvocationOperator: TokenKind.Unknown } call &&
                    call.CommandElements[0].Extent.StartOffset == request.CommandOffset &&
                    string.Equals(call.GetCommandName(), request.Query, StringComparison.OrdinalIgnoreCase), true) is null)
                return null;

            if (await GetBufferDefinitionAsync(request.Text, request.CommandOffset, workspace, cancellationToken).ConfigureAwait(false) is { } local)
                return await ReadAsync(source, request.SourceName, local.Name, local.NameOffset, null, local.ImportWitness).ConfigureAwait(false);
            if (workspace is null) return null;

            if (await GetDotSourcedDefinitionAsync(workspace, cancellationToken).ConfigureAwait(false) is { } helper)
                return await ReadAsync(helper.Target.Text, Label(helper.Target), helper.Name, helper.NameOffset, null, helper.DiskWitness)
                    .ConfigureAwait(false);
            var lookup = new WorkspaceCompletionRequest(workspace.WorkspaceRoot, workspace.Caller, workspace.CaretOffset, workspace.OpenScripts);
            return await GetWorkspaceModuleDefinitionAsync(lookup, cancellationToken).ConfigureAwait(false) is { IsLoaded: false } module
                ? await ReadAsync(module.Target.Text, Label(module.Target), module.Name, module.NameOffset, module.ModuleName, module.DiskWitness)
                    .ConfigureAwait(false)
                : null;

            string Label(WorkspaceScriptSnapshot target) => Path.GetRelativePath(workspace!.WorkspaceRoot, target.SourcePath);

            async Task<HelpContent?> ReadAsync(string text, string file, string name, int offset, string? module,
                IDefinitionDiskWitness? witness) => SourceHelpProjection.Read(text, request.Query, file, name, offset, module, cancellationToken) is { } help &&
                (witness is null || await witness.IsCurrentAsync(cancellationToken).ConfigureAwait(false)) ? help : null;
        }, cancellationToken);
}

internal static class SourceHelpProjection
{
    internal static HelpContent? Read(string text, string query, string file, string name, int offset, string? module,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (text.Length > 131_072 || PowerShellScriptParseService.ParseGuardedEditorSource(text, out var tokens, out var errors) is not { } script ||
            script.Find(node => node is FunctionDefinitionAst { IsWorkflow: false, Parent: not FunctionMemberAst } function &&
                function.Extent.StartOffset < offset && offset < function.Extent.EndOffset &&
                CommandSignatureContext.GetFunctionNameToken(function, tokens) is { } word && word.Extent.StartOffset == offset &&
                word.Text.Equals(name, StringComparison.OrdinalIgnoreCase), true) is not FunctionDefinitionAst definition ||
            errors.Any(error => error.Extent.StartOffset < definition.Extent.EndOffset && error.Extent.EndOffset >= definition.Extent.StartOffset))
            return null;

        var help = definition.GetHelpContent(new Dictionary<Ast, Token[]> { [script] = tokens });
        if (help is { MamlHelpFile: not null } or { ForwardHelpTargetName: not null } or { RemoteHelpRunspace: not null }) return null;

        var signature = DraftFunctionSignature.Read(definition, token, allowLiteralValidateSet: true, allowLiteralHints: true);
        var parameters = (definition.Body.ParamBlock?.Parameters ?? definition.Parameters ?? []).Select(parameter =>
        {
            var parameterName = parameter.Name.VariablePath.UserPath;
            var declared = signature?.Sets.SelectMany(set => set.Parameters).Where(item => item.Name == parameterName).Distinct().ToArray() ?? [];
            var fixedParameter = declared is [var single] ? single : null;
            var type = fixedParameter?.TypeName ?? parameter.Attributes.OfType<TypeConstraintAst>().FirstOrDefault()?.TypeName.FullName ?? "Object";
            return new HelpParameter(parameterName, type, fixedParameter is null ? "" : fixedParameter.IsMandatory ? "True" : "False",
                fixedParameter is null ? "" : fixedParameter.Position?.ToString(CultureInfo.InvariantCulture) ?? "Named",
                fixedParameter is null ? "" : fixedParameter.TakesPipelineInput ? "True" : "False",
                parameter.DefaultValue?.Extent.Text ?? "", "", signature?.Aliases.GetValueOrDefault(parameterName) ?? [],
                Paragraph(help?.Parameters.FirstOrDefault(item => item.Key.Equals(parameterName, StringComparison.OrdinalIgnoreCase)).Value));
        }).ToArray();

        var syntax = signature?.Sets.Select(set => StaticCommandSignatures.FormatSyntax(query, set.Parameters))
            .Distinct(StringComparer.Ordinal).ToArray() ?? [];
        var examples = help?.Examples.Select((example, index) => ReadExample(example, index + 1))
            .Where(example => example.HasRenderableContent).ToArray() ?? [];
        var links = help?.Links.Select(value => value.Trim()).Where(value => value.Length > 0)
            .Select(value => new HelpLink(value, value)).ToArray() ?? [];
        if (help is null && syntax.Length == 0 && parameters.Length == 0) return null;
        var displayName = query[(query.LastIndexOf('\\') + 1)..];
        return new HelpContent(query, displayName, name, module, definition.IsFilter ? "Source filter" : "Source function", null,
            help?.Synopsis?.Trim() ?? "", syntax, Paragraph(help?.Description), parameters, examples, help?.Inputs ?? [], help?.Outputs ?? [],
            Paragraph(help?.Notes), links, links.FirstOrDefault(link => link.HasUri)?.Uri, help?.GetCommentBlock() ?? "")
        {
            SourceHelpFile = file
        };
    }

    private static IReadOnlyList<string> Paragraph(string? text) => string.IsNullOrWhiteSpace(text) ? [] : [text.Trim()];

    private static HelpExample ReadExample(string text, int number)
    {
        var lines = text.ReplaceLineEndings("\n").Trim().Split('\n');
        var boundary = Array.FindIndex(lines, string.IsNullOrWhiteSpace);
        if (boundary < 0) boundary = lines.Length;
        var code = string.Join('\n', lines.Take(boundary).Select(WithoutPrompt)).Trim();
        return new($"Example {number}", [], code, Paragraph(string.Join('\n', lines.Skip(boundary))));

        static string WithoutPrompt(string line)
        {
            var candidate = line.AsSpan().TrimStart();
            var end = candidate.IndexOf('>');
            if (end < 2 || !candidate[..2].Equals("PS", StringComparison.OrdinalIgnoreCase)) return line;
            var path = candidate[2..end].Trim();
            return path.IsEmpty || path[0] is '/' or '~' or '\\' || path is [_, ':', '\\' or '/', ..]
                ? candidate[(end + 1)..].TrimStart().ToString() : line;
        }
    }
}
