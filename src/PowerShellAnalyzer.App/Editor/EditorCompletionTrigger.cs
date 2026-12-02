using System.Management.Automation.Language;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.Editor;

internal static class EditorCompletionTrigger
{
    public static bool IsCandidate(char character) =>
        char.IsLetterOrDigit(character) || character is '_' or '-' or '$' or '@' or '.' or ':' or ' ' or '/' or '\\' or '{' or ';' or ',' or '>' or '[' or ']' or '\'' or '"';

    public static bool IsEligible(string text, int caret)
    {
        var typedOffset = caret - 1;
        if (typedOffset < 0 || typedOffset >= text.Length)
        {
            return false;
        }

        var typed = text[typedOffset];
        if (PowerShellScriptParseService.CheckRequiresDirectiveTrigger(text, caret) is { } requires)
        {
            return requires;
        }
        if (typed == ' ' && PowerShellScriptParseService.CheckUsingPreambleTrigger(text, caret) is { } usingPreamble)
        {
            return usingPreamble;
        }
        var maskedModulePreamble = false;
        if (char.IsLetterOrDigit(typed) || typed is '-' or '_')
        {
            // Module export matching needs a typed name or value prefix. Opting
            // into that must not admit the other discovery-free triggers.
            var masked = PowerShellScriptParseService.MaskWorkspaceModulePreamble(text);
            maskedModulePreamble = !ReferenceEquals(text, masked);
            text = masked;
            if (text[typedOffset] != typed) return false;
        }
        if (typed == '[')
        {
            return PowerShellScriptParseService.OpensDirectIndexKeySlot(text, caret);
        }
        if (typed == '@')
        {
            return PowerShellScriptParseService.OpensSplatVariableSlot(text, caret);
        }
        if (typed is '\'' or '"')
        {
            return OpensEmptyQuotedCommandSlot(text, caret, typed);
        }
        var possibleLoopLabel = typed == ' ' &&
            FollowsLoopControlKeyword(text.AsSpan(0, typedOffset));
        var firstSpaceAfterComma = typed == ' ' && typedOffset > 0 && text[typedOffset - 1] == ',';
        // These passive triggers do not opt into module or assembly discovery.
        var script = possibleLoopLabel || firstSpaceAfterComma || typed is ',' or '>' or ']'
            ? PowerShellScriptParseService.ParseGuardedEditorSource(text, out var tokens, out var errors)
            : PowerShellScriptParseService.ParseEditorCompletionTrigger(text, out tokens, out errors);
        if (script is null)
        {
            return false;
        }

        var outerTokenAtEdit = FindTokenAtOffset(tokens, typedOffset);
        var tokenAtEdit = outerTokenAtEdit;
        if (typed == ']')
        {
            return tokenAtEdit?.Kind == TokenKind.RBracket && OpensStaticMemberSlot(script, text, caret);
        }
        if (typed == ',')
        {
            return tokenAtEdit?.Kind == TokenKind.Comma && OpensCommandArraySlot(script, errors, caret);
        }
        if (firstSpaceAfterComma && FindTokenAtOffset(tokens, typedOffset - 1)?.Kind == TokenKind.Comma)
        {
            return tokenAtEdit is null && OpensCommandArraySlot(script, errors, typedOffset);
        }

        if (tokenAtEdit?.Kind == TokenKind.Comment)
        {
            if (maskedModulePreamble)
            {
                return false;
            }

            var start = tokenAtEdit.Extent.StartOffset;
            if (text.AsSpan(start).StartsWith("<#", StringComparison.Ordinal))
            {
                return IsBlockCommentHelpPosition(text, start, caret);
            }

            // The editor completion service validates the line-comment help owner.
            return IsDirectivePosition(text.AsSpan(start, caret - start).TrimStart('#'));
        }

        // Comments inside string interpolations do not opt into automatic comment help.
        while (tokenAtEdit is StringExpandableToken { NestedTokens: { } nested } &&
            FindTokenAtOffset(nested, typedOffset) is { } child)
        {
            tokenAtEdit = child;
        }

        if (tokenAtEdit?.Kind == TokenKind.Comment)
        {
            return false;
        }

        // Reuse the trigger parse. Newly admitted path shapes also require discovery-free source.
        return typed switch
        {
            '>' => OpensEmptyRedirectionPath(script, errors, text, caret, caret, outerTokenAtEdit),
            ' ' => tokenAtEdit is null && (OpensSpaceSlot(script, text, typedOffset, possibleLoopLabel) ||
                typedOffset > 0 && text[typedOffset - 1] == '>' &&
                OpensEmptyRedirectionPath(script, errors, text, caret, typedOffset, FindTokenAtOffset(tokens, typedOffset - 1)) &&
                PowerShellScriptParseService.CanParseGuardedEditorSource(text) ||
                errors.Length == 0 && OpensPositionalArgumentSlot(script, text, typedOffset)),
            '/' or '\\' => IsCommandPath(script, tokenAtEdit, typedOffset) ||
                (IsLiteralRedirectionPath(script, text, caret, outerTokenAtEdit) ||
                 IsLiteralCommandArrayPath(script, errors, text, caret, outerTokenAtEdit)) &&
                PowerShellScriptParseService.CanParseGuardedEditorSource(text),
            '{' => tokenAtEdit?.Kind == TokenKind.AtCurly,
            ';' => tokenAtEdit?.Kind == TokenKind.Semi && OpensHashtableKey(script, errors, text, typedOffset),
            var character => IsCandidate(character)
        };
    }

    public static bool IsOccupiedStaticMemberSlot(string text, int caret)
    {
        var next = SkipHorizontalWhitespace(text, caret);
        if (!text.AsSpan(next).StartsWith("::", StringComparison.Ordinal) ||
            PowerShellScriptParseService.ParseGuardedEditorSource(text, out _, out _) is not { } script)
        {
            return false;
        }

        // The SDK inserts at the receiver end even if whitespace makes the suffix a separate token.
        return script.Find(node => node is TypeExpressionAst type && type.Extent.EndOffset == caret &&
            (next > caret || GetMemberAccess(type) is { Static: true }), searchNestedScriptBlocks: true) is not null;
    }

    private static bool OpensStaticMemberSlot(ScriptBlockAst script, string text, int caret)
    {
        var next = SkipHorizontalWhitespace(text, caret);

        // Don't insert before an existing member, cast operand or adjacent comment.
        if (next < text.Length && text[next] is not ('\r' or '\n' or '|' or ';' or ',' or ')' or '}' or ']') &&
            !(next > caret && text[next] == '#'))
        {
            return false;
        }

        // Type constraints, inner generic/array brackets and subscripts aren't receivers.
        return script.Find(node => node is TypeExpressionAst type && type.Extent.EndOffset == caret && GetMemberAccess(type) is null,
            searchNestedScriptBlocks: true) is not null;
    }

    private static MemberExpressionAst? GetMemberAccess(TypeExpressionAst type) =>
        type.Parent is MemberExpressionAst member && ReferenceEquals(member.Expression, type) ? member : null;

    private static int SkipHorizontalWhitespace(string text, int offset)
    {
        while (offset < text.Length && text[offset] is ' ' or '\t')
        {
            offset++;
        }

        return offset;
    }

    private static bool IsBlockCommentHelpPosition(string text, int commentStart, int caret)
    {
        var lineStart = caret;
        while (lineStart > commentStart && text[lineStart - 1] is not ('\r' or '\n'))
        {
            lineStart--;
        }

        return IsDirectivePosition(text.AsSpan(lineStart, caret - lineStart));
    }

    private static bool IsDirectivePosition(ReadOnlySpan<char> prefix)
    {
        prefix = prefix.TrimStart();
        if (prefix.IsEmpty || prefix[0] != '.')
        {
            return false;
        }

        var directiveEnd = 1;
        while (directiveEnd < prefix.Length && char.IsAsciiLetter(prefix[directiveEnd]))
        {
            directiveEnd++;
        }

        if (directiveEnd == prefix.Length)
        {
            return true;
        }

        if (!prefix[..directiveEnd].Equals(".PARAMETER", StringComparison.OrdinalIgnoreCase) ||
            !char.IsWhiteSpace(prefix[directiveEnd]))
        {
            return false;
        }

        foreach (var character in prefix[directiveEnd..].TrimStart())
        {
            if (!char.IsLetterOrDigit(character) && character is not ('_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool OpensSpaceSlot(ScriptBlockAst script, string text, int offset, bool possibleLoopLabel) =>
        // Only the first space opening a slot, not whitespace inside or before an existing value.
        script.Find(node => node switch
        {
            CommandAst command => (command.CommandElements[^1].Extent.EndOffset == offset &&
                (command.CommandElements.Count == 1 || command.CommandElements[^1] is CommandParameterAst { Argument: null })) ||
                OpensMidCommandParameterSlot(command, text, offset),
            BreakStatementAst { Label: null } or ContinueStatementAst { Label: null } when possibleLoopLabel =>
                node.Extent.EndOffset == offset && IsInLabeledLoopBody(node),
            _ => false
        }, searchNestedScriptBlocks: true) is not null;

    private static bool OpensMidCommandParameterSlot(CommandAst command, string text, int offset)
    {
        if (!ContainsOffset(command.Extent, offset))
        {
            return false;
        }

        var elements = command.CommandElements;
        for (var index = 1; index + 1 < elements.Count; index++)
        {
            if (elements[index] is CommandParameterAst { Argument: null } parameter &&
                parameter.Extent.EndOffset == offset && parameter.Extent.Text == "-" + parameter.ParameterName &&
                elements[index + 1] is CommandParameterAst next && next.Extent.StartOffset > offset + 1 &&
                text.AsSpan(offset + 1, next.Extent.StartOffset - offset - 1).IndexOfAnyExcept(' ', '\t') < 0)
            {
                // Retain a separator on the right, so a zero-width completion cannot join the next parameter.
                return true;
            }
        }

        return false;
    }

    private static bool OpensPositionalArgumentSlot(ScriptBlockAst script, string text, int offset)
    {
        var caret = offset + 1;
        var next = SkipHorizontalWhitespace(text, caret);
        // Inserting a bare value must not join an existing argument or a directly adjacent comment.
        if (next < text.Length && text[next] is not ('\r' or '\n' or '|' or ';' or ')' or '}') &&
            !(next > caret && text[next] == '#'))
        {
            return false;
        }

        return script.Find(node => node is CommandAst { CommandElements.Count: > 1 } command &&
            command.Extent.EndOffset == offset && command.CommandElements[^1].Extent.EndOffset == offset &&
            command.CommandElements.Skip(1).All(IsPositionalLiteral) &&
            GetLiteralCommandNameWithoutDraft(script, command) is { } name &&
            name.Value.All(static character => char.IsLetterOrDigit(character) || character is '-' or '_'),
            searchNestedScriptBlocks: true) is not null && PowerShellScriptParseService.CanParseGuardedEditorSource(text);

        static bool IsPositionalLiteral(CommandElementAst element) => element switch
        {
            StringConstantExpressionAst literal => literal.Extent.Text != "--%" &&
                literal.StringConstantType is StringConstantType.BareWord or StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted,
            ConstantExpressionAst => true,
            _ => false
        };
    }

    private static bool FollowsLoopControlKeyword(ReadOnlySpan<char> prefix) =>
        EndsWithKeyword(prefix, "break") || EndsWithKeyword(prefix, "continue");

    private static bool EndsWithKeyword(ReadOnlySpan<char> prefix, string keyword)
    {
        if (!prefix.EndsWith(keyword, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var start = prefix.Length - keyword.Length;
        return start == 0 || char.IsWhiteSpace(prefix[start - 1]) || prefix[start - 1] is '{' or ';';
    }

    private static bool IsInLabeledLoopBody(Ast statement)
    {
        // Require a labeled loop body in the statement's own scope. Let the SDK
        // produce and order the candidates instead of guessing at runtime targets.
        for (var child = statement; child.Parent is { } parent; child = parent)
        {
            if (parent is ScriptBlockAst or FunctionDefinitionAst or TrapStatementAst)
            {
                break;
            }
            if (parent is LoopStatementAst { Label.Length: > 0 } loop && ReferenceEquals(child, loop.Body))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsCommandPath(ScriptBlockAst script, Token? token, int offset) =>
        token?.Kind is TokenKind.Generic or TokenKind.Identifier or TokenKind.StringLiteral or TokenKind.StringExpandable &&
        script.Find(node => node is StringConstantExpressionAst or ExpandableStringExpressionAst &&
            node.Parent is CommandAst or CommandParameterAst && ContainsOffset(node.Extent, offset),
            searchNestedScriptBlocks: true) is not null;

    private static bool IsLiteralCommandArrayPath(ScriptBlockAst script, ParseError[] errors, string text, int caret, Token? token) =>
        errors.Length == 0 && IsPathToken(token) &&
        script.Find(node => node is StringConstantExpressionAst path && IsAtLiteralPathEnd(path, token!, text, caret) &&
            (path.Parent is ArrayLiteralAst array && IsDirectCommandArgument(array) || IsWrappedLiteralCommandPath(path)),
            searchNestedScriptBlocks: true) is not null;

    private static bool IsWrappedLiteralCommandPath(StringConstantExpressionAst path)
    {
        var expression = path.Parent is ArrayLiteralAst array ? (ExpressionAst)array : path;
        // @() can run statements. Admit only one literal expression, never a command or a compound body.
        return (expression is not ArrayLiteralAst literal || literal.Elements.All(item => item is StringConstantExpressionAst)) &&
            expression.Parent is CommandExpressionAst { Redirections.Count: 0, Parent: PipelineAst
                { Background: false, PipelineElements.Count: 1, Parent: StatementBlockAst block } } &&
            block.Statements.Count == 1 && block.Traps is not { Count: > 0 } &&
            block.Parent is ArrayExpressionAst wrapped && IsDirectCommandArgument(wrapped);
    }

    private static bool IsDirectCommandArgument(ExpressionAst argument)
    {
        var command = argument.Parent switch
        {
            CommandAst direct => direct,
            CommandParameterAst { Parent: CommandAst parent } parameter when ReferenceEquals(parameter.Argument, argument) => parent,
            _ => null
        };
        return command is { InvocationOperator: TokenKind.Unknown } &&
            command.CommandElements[0] is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } &&
            !command.CommandElements.Any(element => element is VariableExpressionAst { Splatted: true });
    }

    private static bool OpensEmptyQuotedCommandSlot(string text, int caret, char quote)
    {
        var atEnd = caret == text.Length;
        if (!atEnd && text[caret] != quote)
        {
            return false;
        }

        var start = caret - 1;
        var end = atEnd ? caret : caret + 1;
        if (PowerShellScriptParseService.ParseGuardedEditorSource(text, out var tokens, out var errors) is not { } script ||
            FindTokenAtOffset(tokens, start) is not { } token || token.Extent.StartOffset != start || token.Extent.EndOffset != end ||
            token.Kind != (quote == '\'' ? TokenKind.StringLiteral : TokenKind.StringExpandable))
        {
            return false;
        }

        // A lone quote must end the buffer, not consume any existing arguments or comments.
        var valid = atEnd ? errors is [{ ErrorId: "TerminatorExpectedAtEndOfString" } missing] &&
            missing.Extent.StartOffset == start && missing.Extent.EndOffset == end : errors.Length == 0;
        var hasTargetBoundary = end == text.Length || text[end] is ' ' or '\t' or '\r' or '\n' or '|' or ';' or ')' or '}';
        return valid && script.Find(node => node is StringConstantExpressionAst { Value.Length: 0 } argument &&
            argument.Extent.StartOffset == start && argument.Extent.EndOffset == end &&
            (IsDirectCommandArgument(argument) || hasTargetBoundary &&
                argument.Parent is CommandAst { InvocationOperator: TokenKind.Ampersand or TokenKind.Dot } invocation &&
                ReferenceEquals(invocation.CommandElements[0], argument)),
            searchNestedScriptBlocks: true) is not null;
    }

    private static bool OpensEmptyRedirectionPath(ScriptBlockAst script, ParseError[] errors, string text,
        int caret, int operatorEnd, Token? token)
    {
        // Do not join a bare SDK insertion to a right-hand token (including a comment or a partial merge).
        if (token is not FileRedirectionToken file || file.Extent.EndOffset != operatorEnd ||
            (caret < text.Length && text[caret] is not (' ' or '\t' or '\r' or '\n' or '|' or ';' or ')' or '}')))
        {
            return false;
        }

        // The SDK parser represents a missing path as a recovery expression covering the operator.
        return errors.Any(error => error.ErrorId == "MissingFileSpecification" &&
                error.Extent.StartOffset == operatorEnd && error.Extent.EndOffset == operatorEnd) &&
            script.Find(node => node is FileRedirectionAst { Location: ErrorExpressionAst missing } redirection &&
                redirection.Extent.StartOffset == file.Extent.StartOffset && redirection.Extent.EndOffset == operatorEnd &&
                missing.Extent.StartOffset == file.Extent.StartOffset && missing.Extent.EndOffset == operatorEnd,
                searchNestedScriptBlocks: true) is not null;
    }

    private static bool IsLiteralRedirectionPath(ScriptBlockAst script, string text, int caret, Token? token)
    {
        if (!text.Contains('>') || !IsPathToken(token))
        {
            return false;
        }

        return script.Find(node => node is StringConstantExpressionAst path &&
            path.Parent is FileRedirectionAst redirection && ReferenceEquals(redirection.Location, path) &&
            IsAtLiteralPathEnd(path, token!, text, caret),
            searchNestedScriptBlocks: true) is not null;
    }

    private static bool IsPathToken(Token? token) =>
        token?.Kind is TokenKind.Generic or TokenKind.Identifier or TokenKind.StringLiteral or TokenKind.StringExpandable;

    private static bool IsAtLiteralPathEnd(StringConstantExpressionAst path, Token token, string text, int caret)
    {
        // The caret can sit before the item's closing quote, but not before any path suffix.
        var start = token.Extent.StartOffset;
        var end = token.Extent.EndOffset;
        return path.Extent.StartOffset == start && path.Extent.EndOffset == end &&
            (path.StringConstantType == StringConstantType.BareWord && end == caret ||
             path.StringConstantType is StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted &&
             end == caret + 1 && text[caret] is '\'' or '"' && text[start] == text[caret]);
    }

    private static bool OpensCommandArraySlot(ScriptBlockAst script, ParseError[] errors, int commaEnd)
    {
        // A complete array (including an existing next item) has no recovery
        // node. Require the SDK parser's zero-width gap at the typed comma.
        return errors is [{ ErrorId: "MissingExpression" } missing] &&
            missing.Extent.StartOffset == commaEnd && missing.Extent.EndOffset == commaEnd &&
            script.Find(node => node is ErrorExpressionAst { NestedAst.Count: > 0 } argument &&
                argument.Extent.EndOffset == commaEnd && argument.NestedAst.All(item => item is ConstantExpressionAst) &&
                IsLastLiteralCommandArgument(script, argument), searchNestedScriptBlocks: true) is not null;
    }

    private static bool IsLastLiteralCommandArgument(ScriptBlockAst script, ErrorExpressionAst argument)
    {
        var (command, element) = argument.Parent switch
        {
            CommandAst parent => (parent, (Ast)argument),
            CommandParameterAst { Parent: CommandAst parent } parameter when ReferenceEquals(parameter.Argument, argument) =>
                (parent, (Ast)parameter),
            _ => (null, null)
        };
        return command is not null && ReferenceEquals(command.CommandElements[^1], element) &&
            GetLiteralCommandNameWithoutDraft(script, command) is not null;
    }

    private static StringConstantExpressionAst? GetLiteralCommandNameWithoutDraft(ScriptBlockAst script, CommandAst command)
    {
        if (command is not { InvocationOperator: TokenKind.Unknown, Redirections.Count: 0 } ||
            command.CommandElements[0] is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } name ||
            name.Extent.Text != name.Value ||
            command.CommandElements.Any(part => part is VariableExpressionAst { Splatted: true }))
        {
            return null;
        }

        // The SDK can bind to drafts anywhere in the buffer on its argument
        // path. Don't add a new automatic request for draft parameter metadata.
        return script.Find(node => node is FunctionDefinitionAst definition &&
                definition.Name.AsSpan(definition.Name.LastIndexOf(':') + 1).Equals(name.Value, StringComparison.OrdinalIgnoreCase),
            searchNestedScriptBlocks: true) is null ? name : null;
    }

    private static bool OpensHashtableKey(ScriptBlockAst script, ParseError[] errors, string text, int offset)
    {
        return script.Find(node => node is HashtableAst table && ContainsOffset(table.Extent, offset) &&
            table.KeyValuePairs.Any(pair => EndsBeforeSeparator(pair.Item2)), searchNestedScriptBlocks: true) is not null;

        bool EndsBeforeSeparator(StatementAst value)
        {
            var extent = value.Extent;
            // Recovery can end an unfinished nested value just before its internal semicolon.
            return value is not ErrorStatementAst && extent.EndOffset <= offset &&
                text.AsSpan(extent.EndOffset, offset - extent.EndOffset).Trim().IsEmpty &&
                !errors.Any(error => error.Extent.StartOffset >= extent.StartOffset && error.Extent.StartOffset <= offset);
        }
    }

    private static Token? FindTokenAtOffset(IReadOnlyList<Token> tokens, int offset)
    {
        foreach (var token in tokens)
        {
            if (ContainsOffset(token.Extent, offset))
            {
                return token;
            }
        }

        return null;
    }

    private static bool ContainsOffset(IScriptExtent extent, int offset) =>
        extent.StartOffset <= offset && offset < extent.EndOffset;
}
