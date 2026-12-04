using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed class PowerShellScriptParseService : IScriptParseService
{
    public static bool OpensDirectIndexKeySlot(string source, int caret) => IndexKeyCompletion.OpensDirectSlot(source, caret);

    public static bool OpensSplatVariableSlot(string source, int caret) => SplatVariableCompletion.OpensSlot(source, caret);

    public static Task<SourceParameterUse?> GetSourceParameterUseAsync(string source, int caret,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => SourceParameterDefinition.FindUse(source, caret, cancellationToken), cancellationToken);

    public static Task<SourceParameterDeclaration?> GetSourceParameterDeclarationAsync(string source, SourceParameterUse use,
        int commandOffset, bool scriptEntry, CancellationToken cancellationToken = default) =>
        Task.Run(() => SourceParameterDefinition.FindDeclaration(source, use, commandOffset, scriptEntry, cancellationToken), cancellationToken);

    public static Task<bool> IsSourceParameterDeclarationAsync(string source, int caret, CancellationToken cancellationToken = default) =>
        Task.Run(() => ParseGuardedEditorSource(MaskWorkspaceModulePreamble(source), out var tokens, out var errors) is { } script &&
            errors.Length == 0 && SourceParameterDefinition.ReadDeclarationAt(script, tokens, caret) is not null, cancellationToken);

    public static Task<SourceVariableNavigation> GetSourceVariableNavigationAsync(WorkspaceSource source, int caret,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => SourceVariableNavigationResolver.Find(source, caret, cancellationToken), cancellationToken);

    public static Task<WorkspaceRenameAnalysis> AnalyzeSourceVariableRenameAsync(WorkspaceSource source, int caret,
        string newName, CancellationToken cancellationToken = default) =>
        Task.Run(() => SourceVariableNavigationResolver.AnalyzeRename(source, caret, newName, cancellationToken), cancellationToken);

    public static bool? CheckRequiresDirectiveTrigger(string source, int caret) => RequiresDirectiveCompletion.CheckTrigger(source, caret);

    public static bool? CheckUsingPreambleTrigger(string source, int caret) => UsingPreambleCompletion.CheckSpaceTrigger(source, caret);

    public static bool MightImportWorkspaceModule(string source) => WorkspaceModuleCompletion.MightImportWorkspaceModule(source);

    public static bool MightInvokeWorkspaceScript(string source) => WorkspaceScriptInvocation.MightCallScript(source);

    public static bool MightReadWorkspaceData(string source) => SourceOutputCompletion.MightReadWorkspaceData(source);

    public static bool MightNavigateToWorkspaceScript(string source, int offset)
    {
        if ((uint)offset > (uint)source.Length) return false;
        var start = source.AsSpan(0, offset).LastIndexOfAny('\r', '\n') + 1;
        var lineEnd = source.AsSpan(offset).IndexOfAny('\r', '\n');
        return WorkspaceScriptInvocation.MightCallScript(source.AsSpan(start, (lineEnd < 0 ? source.Length : offset + lineEnd) - start));
    }

    public static string MaskWorkspaceModulePreamble(string source) =>
        WorkspaceModuleCompletion.MaskWorkspacePreamble(source)?.Text ?? source;

    public Task<IDebugSelectionPlan?> PrepareDebugSelectionAsync(string source, string path, int offset, int length,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => NativeDebugSelectionPlan.Prepare(source, path, offset, length, cancellationToken), cancellationToken);

    public static bool CanParseGuardedEditorSource(string source) =>
        // Requirements are not inert comments: the SDK can reparse their contents.
        !source.Contains("#requires", StringComparison.OrdinalIgnoreCase) && CommandSignatureContext.CanParseWithoutDiscovery(source);

    public static ScriptBlockAst? ParseGuardedEditorSource(string source, out Token[] tokens, out ParseError[] errors)
    {
        if (!CanParseGuardedEditorSource(source))
        {
            tokens = [];
            errors = [];
            return null;
        }

        return CommandSignatureContext.ParseWithIsolatedDynamicKeywords(source, out tokens, out errors);
    }

    // Asking whether a keystroke should trigger completion must never start discovery.
    // Explicit SDK completion still has its separate native routes.
    public static ScriptBlockAst? ParseEditorCompletionTrigger(string scriptText, out Token[] tokens, out ParseError[] errors)
    {
        if (EditorCompletionGuard.Classify(scriptText) is
            EditorCompletionGuard.Route.Decline or EditorCompletionGuard.Route.NativeWithoutExtraParsing)
        {
            tokens = [];
            errors = [];
            return null;
        }

        return ParsePassiveEditorText(scriptText, out tokens, out errors);
    }

    public Task<ScriptParseResult> ParseAsync(string scriptText, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var script = Parser.ParseInput(scriptText, out var tokens, out var errors);
            return ProjectParse(scriptText, script, tokens, errors, cancellationToken);
        }, cancellationToken);

    public Task<ScriptParseResult?> ParseEditorSourceAsync(string scriptText, CancellationToken cancellationToken = default) =>
        ParseWorkspaceSourceAsync(scriptText, cancellationToken);

    public Task<ScriptParseResult?> ParseWorkspaceSourceAsync(string scriptText, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            if (ParsePassiveEditorText(scriptText, out var tokens, out var errors) is { } script)
                return ProjectParse(scriptText, script, tokens, errors, cancellationToken);
            if (SyntaxOnlyDependencyPreamble.ReadSyntaxOnly(scriptText, cancellationToken) is not { } scan) return null;

            cancellationToken.ThrowIfCancellationRequested();
            // Imported types are intentionally absent. Never pass the masked AST to Run Paragraph.
            errors = scan.Errors.Where(error => error.ErrorId != "TypeNotFound").ToArray();
            return new ScriptParseResult(ProjectIssues(errors, scriptText), FindFolds(scriptText, scan.Tokens, cancellationToken),
                errors.Any(error => error.IncompleteInput))
            {
                IsSyntaxOnly = true,
                DocumentSymbols = ProjectDocumentSymbols(scriptText, scan.Script, scan.Tokens, errors, cancellationToken)
            };
        }, cancellationToken);

    internal static ScriptBlockAst? ParsePassiveEditorText(string text, out Token[] tokens, out ParseError[] errors)
    {
        if (!text.Contains("#requires", StringComparison.OrdinalIgnoreCase) &&
            !CommandSignatureContext.MayDiscoverFromKeyword(text) &&
            !CommandSignatureContext.MayProbeAssembly(text, allowUnqualifiedTypeLists: true))
            return CommandSignatureContext.ParseWithIsolatedDynamicKeywords(text, out tokens, out errors);

        tokens = [];
        errors = [];
        return null;
    }

    private static ScriptParseResult ProjectParse(string text, ScriptBlockAst script, Token[] tokens, ParseError[] errors,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ScriptParseResult(ProjectIssues(errors), FindFolds(text, tokens, cancellationToken),
            errors.Any(error => error.IncompleteInput))
        {
            ParagraphLayout = ParagraphExecutionService.ProjectLayout(script, tokens, errors),
            DocumentSymbols = ProjectDocumentSymbols(text, script, tokens, errors, cancellationToken)
        };
    }

    private static IReadOnlyList<SourceSymbol> ProjectDocumentSymbols(string text, ScriptBlockAst script, Token[] tokens,
        ParseError[] errors, CancellationToken token) => text.Length <= 512 * 1024
        ? WorkspaceSymbolParser.Project(text, script, tokens, errors, token)
            .OrderBy(symbol => symbol.ScopeStart).ThenByDescending(symbol => symbol.ScopeEnd).Take(5_000).ToArray()
        : [];

    public Task<ScriptDelimiterMatch?> FindDelimiterMatchAsync(string scriptText, int caretOffset, CancellationToken cancellationToken = default) =>
        Task.Run(() => DelimiterMatching.Find(scriptText, caretOffset, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<ScriptSelectionRange>> GetSelectionExpansionAsync(string source, ScriptSelectionRange seed,
        CancellationToken cancellationToken = default) => Task.Run(() => ScriptStructureSelection.Expand(source, seed, cancellationToken), cancellationToken);

    public Task<ScriptFormatResult> FormatEditorSourceAsync(string source, ScriptFormatSelection? selection,
        CancellationToken cancellationToken = default) => Task.Run(() => ScriptWhitespaceFormatter.Format(source, selection, cancellationToken), cancellationToken);

    public Task<RunnableRegionAnalysis> PlanRunnableRegionAsync(string source, ScriptSelectionRange selection,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => RunnableRegionAuthoring.Plan(source, selection, cancellationToken), cancellationToken);

    public Task<bool> VerifyRunnableRegionAsync(string source, RunnableRegionEdit edit,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => RunnableRegionAuthoring.Verify(source, edit, cancellationToken), cancellationToken);

    internal static Task<IReadOnlyList<ParseIssue>> ParseOnWorkerAsync(string scriptText, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<ParseIssue>>(() =>
        {
            Parser.ParseInput(scriptText, out _, out var errors);
            cancellationToken.ThrowIfCancellationRequested();

            return ProjectIssues(errors);
        }, cancellationToken);

    private static ParseIssue[] ProjectIssues(ParseError[] errors, string? originalText = null) => errors.Select(error => new ParseIssue(
        error.Message,
        error.Extent.StartLineNumber,
        error.Extent.StartColumnNumber,
        originalText is not null && error.Extent.StartOffset >= 0 && error.Extent.EndOffset >= error.Extent.StartOffset &&
            error.Extent.EndOffset <= originalText.Length ? originalText[error.Extent.StartOffset..error.Extent.EndOffset] : error.Extent.Text,
        error.Extent.StartOffset,
        error.Extent.EndOffset)).ToArray();

    internal static ScriptFold[] FindFolds(string text, Token[] tokens, CancellationToken cancellationToken)
    {
        var folds = new List<ScriptFold>();
        var braces = new Stack<Token>();
        var regions = new Stack<(Token Open, string Title)>();

        // Pair real delimiters from the parser, not recovered AST extents (which may end at EOF).
        // Don't descend into expandable-string tokens: their interpolation is part of the literal here.
        foreach (var token in tokens)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (token.Kind)
            {
                case TokenKind.LCurly or TokenKind.AtCurly:
                    braces.Push(token);
                    break;
                case TokenKind.RCurly when braces.TryPop(out var open):
                    var hashtable = open.Kind == TokenKind.AtCurly;
                    AddFold(open, token, hashtable ? ScriptFoldKind.Hashtable : ScriptFoldKind.Block,
                        hashtable ? "@{...}" : "{...}");
                    break;
                case TokenKind.Comment when TryReadRegionDirective(text, token, out var startsRegion, out var name):
                    if (startsRegion)
                        regions.Push((token, name.Length == 0 ? "#region" : $"#region {name}"));
                    else if (regions.TryPop(out var region))
                        AddFold(region.Open, token, ScriptFoldKind.Region, region.Title);
                    break;
            }
        }

        return folds.OrderBy(fold => fold.StartOffset).ToArray();

        void AddFold(Token open, Token close, ScriptFoldKind kind, string title)
        {
            if (open.Extent.StartLineNumber < close.Extent.StartLineNumber)
            {
                folds.Add(new ScriptFold(open.Extent.StartOffset, close.Extent.EndOffset, kind, title));
            }
        }

    }

    internal static bool TryReadRegionDirective(string text, Token token, out bool opens, out ReadOnlySpan<char> name)
    {
        opens = false;
        name = default;
        if (token.Kind != TokenKind.Comment) return false;
        var extent = token.Extent;
        var comment = text.AsSpan(extent.StartOffset, extent.EndOffset - extent.StartOffset).TrimEnd();
        opens = IsDirective(comment, "#region");
        if (!opens && !IsDirective(comment, "#endregion")) return false;
        var prefixLength = extent.StartColumnNumber - 1;
        if (!text.AsSpan(extent.StartOffset - prefixLength, prefixLength).IsWhiteSpace()) return false;
        if (opens) name = comment["#region".Length..].Trim();
        return true;

        static bool IsDirective(ReadOnlySpan<char> comment, ReadOnlySpan<char> directive) =>
            comment.StartsWith(directive, StringComparison.OrdinalIgnoreCase) &&
            (comment.Length == directive.Length || char.IsWhiteSpace(comment[directive.Length]));
    }
}
