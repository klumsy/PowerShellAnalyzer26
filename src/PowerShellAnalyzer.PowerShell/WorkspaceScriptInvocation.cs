using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class WorkspaceScriptInvocation
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static bool MightCallScript(ReadOnlySpan<char> text) => text.Contains(".ps1", StringComparison.OrdinalIgnoreCase);

    internal sealed record RelativeContext(string? Directory, Func<string, string, CancellationToken, Task<bool>> ConfirmAsync);

    public static CompletionItem[]? Complete(WorkspaceCompletionRequest request, Func<string, bool> hasOverride, CancellationToken token,
        RelativeContext? relative = null)
    {
        var text = request.Caller.Text;
        var caret = request.CaretOffset;
        if (Find(request, onName: false, token, relative) is not { } call || EditorDraftScope.HasUncertainParameters(call.Command))
            return null;

        var slot = EditorDraftCompletion.FindSlot(text, caret, call.Caller, call.Tokens);
        if (slot is not { Kind: EditorDraftCompletion.SlotKind.ParameterName } || !ReferenceEquals(slot.Command, call.Command))
        {
            slot = call.Command.CommandElements.Skip(1).OfType<StringConstantExpressionAst>().FirstOrDefault(value =>
                value.Value == "-" && value.Extent.Text == "-" && value.Extent.EndOffset == caret) is { } dash
                ? new(call.Command, dash.Extent, "-", EditorDraftCompletion.SlotKind.ParameterName) : null;
        }

        var valueSite = slot is null ? DotSourcedLiteralValues.FindValueSite(text, caret, call.Caller, call.Tokens,
            call.Command, call.Command.CommandElements[0], []) : null;
        if (slot is null && valueSite is null || hasOverride(call.InvocationPath) ||
            ReadTarget(call, request.OpenScripts, token) is not { } target ||
            DraftFunctionSignature.Read(target.Script, null, token, allowLiteralValidateSet: true) is not { } signature)
            return null;

        var rows = slot is not null
            ? ParameterNames(signature, slot).Select(parameter => new CompletionItem(
                "-" + parameter, parameter, $"Parameter of {call.RelativePath}", slot.Extent.StartOffset,
                slot.Extent.EndOffset - slot.Extent.StartOffset, CompletionKind.ParameterName)).ToArray()
            : DotSourcedLiteralValues.ProjectValues(call.Command, valueSite!, signature, target.Script.ParamBlock?.Parameters,
                call.RelativePath, []);
        // Keep the SDK's normal file/value completion when there is no matching literal choice.
        return (slot is not null || rows.Length > 0) && target.Witness.IsCurrent(token)
            ? rows.Select(row => row with { SourceDiskWitness = target.Witness }).ToArray() : null;
    }

    private static IEnumerable<string> ParameterNames(DraftFunctionSignature signature, EditorDraftCompletion.CompletionSlot slot)
    {
        var declared = EditorDraftCompletion.MatchDeclaredParameters(signature, slot);
        if (!signature.IsAdvanced) return declared;
        var used = slot.Command.CommandElements.OfType<CommandParameterAst>().Where(item => item.Extent.StartOffset != slot.Extent.StartOffset)
            .Select(item => item.ParameterName).ToArray();
        return declared.Concat(Cmdlet.CommonParameters.Where(parameter =>
            parameter.AsSpan().StartsWith(slot.Prefix.AsSpan(1), StringComparison.OrdinalIgnoreCase) &&
            !used.Any(name => parameter.StartsWith(name, StringComparison.OrdinalIgnoreCase))));
    }

    public static SignatureProjection? Signature(WorkspaceSignatureHelpRequest request, CancellationToken token, RelativeContext? relative = null)
    {
        if (Find(new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts), onName: false, token, relative) is not { } call ||
            EditorDraftScope.HasUncertainParameters(call.Command) || ReadTarget(call, request.OpenScripts, token) is not { } target ||
            DraftFunctionSignature.Read(target.Script, null, token, allowLiteralValidateSet: true) is not { } signature)
            return null;

        var context = new CommandSignatureContext(call.Command.CommandElements[0].Extent.Text, call.Command, request.CaretOffset, null, null);
        var source = target.FromDraft ? CommandSignatureSource.LocalScriptDraft : CommandSignatureSource.LocalScriptDisk;
        return StaticCommandSignatures.ProjectDeclaration(Path.GetFileName(call.TargetPath), signature, context, null, source) is { } help &&
            target.Witness.IsCurrent(token) ? new(help with { SourceFileName = call.RelativePath, SourceDiskWitness = target.Witness },
                call.InvocationPath, call.Relative?.Directory) : null;
    }

    public static DefinitionProjection? Definition(WorkspaceCompletionRequest request, CancellationToken token, RelativeContext? relative = null)
    {
        if (Find(request, onName: true, token, relative) is not { } call || ReadTarget(call, request.OpenScripts, token) is not { } target)
            return null;
        var offset = target.Script.ParamBlock?.Extent.StartOffset ?? target.Tokens.FirstOrDefault(item =>
            item.Kind is not (TokenKind.NewLine or TokenKind.Comment or TokenKind.EndOfInput))?.Extent.StartOffset;
        return offset is { } location && target.Witness.IsCurrent(token)
            ? new(new(target.Source, location, target.FromDraft, target.Witness), call.InvocationPath, call.Relative?.Directory) : null;
    }

    internal static SplatKeyCompletion.WorkspaceParameters? ReadSplatParameters(WorkspaceCompletionRequest request,
        Func<string, bool> hasOverride, CancellationToken token, RelativeContext? relative)
    {
        if (Find(request, onName: true, token, relative) is not { } call || hasOverride(call.InvocationPath) ||
            ReadTarget(call, request.OpenScripts, token) is not { } target ||
            DraftFunctionSignature.Read(target.Script, null, token, allowLiteralValidateSet: !MayShadowValidateSet(target.Script)) is not { } signature ||
            !target.Witness.IsCurrent(token))
            return null;
        return new(signature, call.RelativePath, target.Witness);

        static bool MayShadowValidateSet(ScriptBlockAst script) => script.Find(node => node is TypeDefinitionAst type &&
            (type.Name.Equals("ValidateSet", StringComparison.OrdinalIgnoreCase) ||
             type.Name.Equals("ValidateSetAttribute", StringComparison.OrdinalIgnoreCase)), true) is not null;
    }

    internal static OutputProjection? ReadOutput(WorkspaceCompletionRequest request, Func<string, bool> hasOverride,
        CancellationToken token, RelativeContext? relative)
    {
        if (Find(request, onName: true, token, relative, resultProducer: true) is not { } call ||
            hasOverride(call.InvocationPath) || EditorDraftScope.HasUncertainParameters(call.Command) ||
            ReadTarget(call, request.OpenScripts, token) is not { Script.DynamicParamBlock: null } target ||
            SourceOutputCompletion.ReadShape(target.Script, target.Script, allowDeclaredType: true, token) is not { } shape ||
            !target.Witness.IsCurrent(token)) return null;

        var declarations = target.Script.FindAll(node => node is FunctionDefinitionAst, searchNestedScriptBlocks: true)
            .Cast<FunctionDefinitionAst>().Select(CommandSignatureContext.UnqualifiedName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(new(shape, call.RelativePath, declarations, target.Witness), call.InvocationPath, call.Relative?.Directory);
    }

    private static Call? Find(WorkspaceCompletionRequest request, bool onName, CancellationToken token,
        RelativeContext? relativeContext, bool resultProducer = false)
    {
        var (workspaceRoot, caller, caret, _) = request;
        var text = caller.Text;
        if ((uint)caret > (uint)text.Length || text.Length > DiskSiblingSource.MaximumBytes || !MightCallScript(text) ||
            DiskSiblingSource.NormalizeLocalPath(workspaceRoot) is not { } root ||
            DiskSiblingSource.NormalizeLocalPath(caller.SourcePath) is not { } callerPath || !WorkspaceModuleExports.IsInside(root, callerPath) ||
            !Path.GetExtension(callerPath).Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
            PowerShellScriptParseService.ParseGuardedEditorSource(text, out var tokens, out var errors) is not
                { UsingStatements.Count: 0, DynamicParamBlock: null } script || errors.Length != 0 ||
            tokens.Any(item => item.Kind == TokenKind.Comment && caret >= item.Extent.StartOffset && caret <= item.Extent.EndOffset) ||
            script.FindAll(node => node is CommandAst or ScriptBlockExpressionAst or SubExpressionAst or ParenExpressionAst or ArrayExpressionAst,
                searchNestedScriptBlocks: true).Where(node => ContainsCaret(node, text, caret))
                .OrderByDescending(node => node.Extent.StartOffset).ThenBy(node => node.Extent.EndOffset).FirstOrDefault()
                is not CommandAst { InvocationOperator: TokenKind.Ampersand or TokenKind.Dot or TokenKind.Unknown, Redirections.Count: 0 } command)
            return null;

        var name = command.CommandElements[0];
        if (onName && (caret < name.Extent.StartOffset || caret > name.Extent.EndOffset) ||
            resultProducer && command.InvocationOperator == TokenKind.Dot)
            return null;

        string? targetPath = null;
        string? invocationPath = null;
        RelativeContext? relativeUse = null;
        if (name is ExpandableStringExpressionAst expandable && command.InvocationOperator is TokenKind.Ampersand or TokenKind.Dot &&
            DotSourcedDefinitionResolver.GetHelperRelativePath(expandable) is { } relative)
        {
            var directory = Path.GetDirectoryName(callerPath)!;
            targetPath = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
            invocationPath = directory + "/" + relative;
        }
        else if (name is StringConstantExpressionAst literal && IsOrdinaryPathLiteral(literal))
        {
            invocationPath = literal.Value;
            if (WorkspaceRelativePath.IsExplicit(invocationPath))
            {
                relativeUse = relativeContext;
                targetPath = WorkspaceRelativePath.Resolve(root, relativeUse?.Directory, invocationPath, token);
            }
            else targetPath = OperatingSystem.IsWindows() ? invocationPath.Replace('/', '\\') : invocationPath;
        }

        if (targetPath is null || DiskSiblingSource.NormalizeLocalPath(targetPath) is not { } path || Paths.Equals(callerPath, path) ||
            !Path.GetExtension(path).Equals(".ps1", StringComparison.OrdinalIgnoreCase) || !WorkspaceModuleExports.IsInside(root, path) ||
            !HasStablePathBindings(script, command, token, resultProducer) || !DiskSiblingSource.IsOrdinaryFile(callerPath, token))
            return null;
        return new(callerPath, path, invocationPath!, Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'),
            script, tokens, command, relativeUse);
    }

    private static bool ContainsCaret(Ast node, string source, int caret)
    {
        if (node is not CommandAst command)
            return node.Extent.StartOffset < caret && caret < node.Extent.EndOffset;
        return command.CommandElements[0].Extent.StartOffset <= caret &&
            (caret <= command.Extent.EndOffset || source.AsSpan(command.Extent.EndOffset, caret - command.Extent.EndOffset)
                .IndexOfAnyExcept(' ', '\t') < 0);
    }

    internal static bool IsOrdinaryPathLiteral(StringConstantExpressionAst literal)
    {
        var raw = literal.Extent.Text.AsSpan();
        return literal.Value.Length <= 4096 && literal.Value.AsSpan().IndexOfAny("*?[\r\n") < 0 &&
            (!OperatingSystem.IsWindows() || literal.Value.Length > 2 && !literal.Value.AsSpan(2).Contains(':')) &&
            (literal.StringConstantType == StringConstantType.BareWord && raw.SequenceEqual(literal.Value) ||
             literal.StringConstantType is StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted &&
             raw.Length >= 2 && raw[1..^1].SequenceEqual(literal.Value));
    }

    private static bool HasStablePathBindings(ScriptBlockAst script, CommandAst command, CancellationToken token, bool resultProducer)
    {
        // Even an absolute PowerShell command path can be the name of an alias.
        // Don't infer past an arbitrary command, nested scope or prior iteration.
        if (command.Parent is not PipelineAst pipeline || pipeline.PipelineElements[0] != command ||
            script.EndBlock is not { Unnamed: true, Traps: null or { Count: 0 } } root ||
            (resultProducer ? SourceOutputCompletion.FindProducerStatement(pipeline, root)
                : ReferenceEquals(pipeline.Parent, root) ? pipeline : null) is not { } use ||
            script.ParamBlock?.Parameters.Any(parameter => IsScriptRoot(parameter.Name)) == true ||
            DraftFunctionSignature.Read(script, null, token, allowLiteralValidateSet: true) is null)
            return false;

        foreach (var statement in root.Statements)
        {
            token.ThrowIfCancellationRequested();
            if (ReferenceEquals(statement, use)) return true;
            if (SplatKeyCompletion.IsVerifiedSourceInitializer(statement, command) ||
                statement is FunctionDefinitionAst definition && CommandSignatureContext.IsBareName(definition.Name) ||
                statement is AssignmentStatementAst
                {
                    Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true } variable,
                    Right: CommandExpressionAst { Redirections.Count: 0, Expression: ConstantExpressionAst }
                } && !IsScriptRoot(variable))
                continue;
            return false;
        }
        return false;

        static bool IsScriptRoot(VariableExpressionAst variable) =>
            variable.VariablePath.UserPath.Equals("PSScriptRoot", StringComparison.OrdinalIgnoreCase);
    }

    private static Target? ReadTarget(Call call, IReadOnlyList<WorkspaceScriptSnapshot> snapshots, CancellationToken token)
    {
        var drafts = snapshots.Where(item => Paths.Equals(DiskSiblingSource.NormalizeLocalPath(item.SourcePath), call.TargetPath)).Take(2).ToArray();
        if (drafts.Length > 1) return null;
        var draft = drafts.SingleOrDefault();
        var disk = draft is null ? DiskSiblingSource.Read(call.TargetPath, token) : null;
        var source = draft ?? (disk is null ? null : new WorkspaceScriptSnapshot(call.TargetPath, disk.Text, 0));
        if (source is null || source.Text.Length > DiskSiblingSource.MaximumBytes ||
            PowerShellScriptParseService.ParseGuardedEditorSource(source.Text, out var tokens, out var errors) is not
                { UsingStatements.Count: 0 } script || errors.Length != 0)
            return null;
        return new(source, script, tokens, draft is not null, new(call.CallerPath, call.TargetPath, disk?.Version, call.InvocationPath, call.Relative));
    }

    public sealed record DefinitionProjection(WorkspaceScriptDefinitionLocation Location, string InvocationPath, string? Directory);
    public sealed record SignatureProjection(CommandSignatureHelp Help, string InvocationPath, string? Directory);
    internal sealed record OutputProjection(SourceOutputCompletion.Declaration Declaration, string InvocationPath, string? Directory);
    private sealed record Call(string CallerPath, string TargetPath, string InvocationPath, string RelativePath,
        ScriptBlockAst Caller, Token[] Tokens, CommandAst Command, RelativeContext? Relative);
    private sealed record Target(WorkspaceScriptSnapshot Source, ScriptBlockAst Script, Token[] Tokens, bool FromDraft, Witness Witness);
    private sealed record Witness(string Caller, string Target, DiskSiblingSource.Stamp? Stamp, string Invocation, RelativeContext? Relative) : IDefinitionDiskWitness
    {
        public async Task<bool> IsCurrentAsync(CancellationToken token) => await Task.Run(() => IsCurrent(token), token).ConfigureAwait(false) &&
            (Relative is not { Directory: { } directory } || await Relative.ConfirmAsync(Invocation, directory, token).ConfigureAwait(false));
        public bool IsCurrent(CancellationToken token) => (Relative?.Directory is not { } directory ||
                DiskSiblingSource.ReadDirectoryStamp(directory, token) is not null) && DiskSiblingSource.IsOrdinaryFile(Caller, token) &&
            (Stamp is { } stamp ? DiskSiblingSource.IsCurrent(Target, stamp, token) : DiskSiblingSource.IsOrdinaryFile(Target, token));
    }
}
