using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Language;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class SourceOutputCompletion
{
    private const string EmptyMember = "PsaSourceOutputMember";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private enum ParsedDataKind { None, JsonLiteral, Rows, KeyedRecord }

    internal static CompletionItem[]? TryComplete(string source, int caret, WorkspaceCompletionRequest? request, bool editor,
        Func<WorkspaceCompletionRequest, IReadOnlyList<VariablePath>, Declaration?> resolve, Func<VariablePath, bool> hasLiveVariable,
        Func<string, IReadOnlyList<VariablePath>, IDefinitionDiskWitness?> witnessDraftBinding,
        Func<CompletionItem[]> readNative,
        Func<string, Func<string, bool>, CommandInfo?> findConsumer, Func<string, int, CompletionItem[]> complete,
        Func<IDefinitionDiskWitness, string, Type, IDefinitionDiskWitness> watchConsumer,
        StockProducerWitness watchStockProducer, Func<IDefinitionDiskWitness, IReadOnlyList<string>, IDefinitionDiskWitness?> watchNotes,
        Func<IDefinitionDiskWitness, ConfirmImpact, IDefinitionDiskWitness?> watchShouldProcess,
        Func<IDefinitionDiskWitness, Type, string, IDefinitionDiskWitness?> watchCollectionMethod,
        DataWorkspaceContext dataWorkspace,
        CancellationToken token)
    {
        var original = request?.Caller.Text ?? source;
        var mightBeLocal = original.Contains("pscustomobject", StringComparison.OrdinalIgnoreCase) ||
            editor && original.Contains("OutputType", StringComparison.OrdinalIgnoreCase);
        var mightBeJson = original.Contains(JsonConverterName, StringComparison.OrdinalIgnoreCase);
        var mightBeCsv = original.Contains(CsvConverterName, StringComparison.OrdinalIgnoreCase) ||
            request is not null && original.Contains(CsvImporterName, StringComparison.OrdinalIgnoreCase);
        var mightBeStringData = original.Contains(StringDataConverterName, StringComparison.OrdinalIgnoreCase);
        var mightBeDataFile = request is not null && MightReadWorkspaceConfiguration(original);
        var mightBeExternal = request is not null && (WorkspaceScriptInvocation.MightCallScript(original) ||
            PowerShellScriptParseService.MightImportWorkspaceModule(original) ||
            original.Contains("PSScriptRoot", StringComparison.OrdinalIgnoreCase));
        var mightBeCollectionLiteral = original.Contains("@{", StringComparison.Ordinal) &&
            (original.Contains("Where", StringComparison.OrdinalIgnoreCase) || original.Contains("ForEach", StringComparison.OrdinalIgnoreCase));
        if (original.Length > 65_536 || caret <= 0 || caret > original.Length ||
            !mightBeLocal && !mightBeExternal && !mightBeJson && !mightBeCsv && !mightBeDataFile && !mightBeCollectionLiteral &&
                !mightBeStringData ||
            !original.AsSpan(0, caret).ContainsAny('.', '|', '['))
            return null;

        var preamble = WorkspaceModuleCompletion.MaskWorkspacePreamble(original);
        var text = preamble?.Text ?? original;
        token.ThrowIfCancellationRequested();
        var script = ParseOutputSource(text, mightBeJson || mightBeCsv || mightBeStringData, out var tokens, out var errors);
        var inserted = text[caret - 1] == '.' && errors.Any(error =>
            error.ErrorId == "MissingPropertyName" && error.Extent.StartOffset == caret && error.Extent.EndOffset == caret);
        if (inserted)
        {
            // An empty member before an operator can also cause secondary parse errors.
            // Only use the placeholder AST if repairing this one slot clears them all.
            text = text.Insert(caret, EmptyMember);
            original = original.Insert(caret, EmptyMember);
            script = ParseOutputSource(text, mightBeJson || mightBeCsv || mightBeStringData, out tokens, out errors);
            if (errors.Length != 0) return null;
        }
        if (script is null ||
            ((errors.Length == 0 ? FindMember(script, text, caret, inserted, hasLiveVariable) : null) ??
                FindIndexKey(script, text, caret, errors, hasLiveVariable) ??
                (errors.Length == 0 ? FindProperty(script, text, caret, hasLiveVariable) : null)) is not { } slot)
            return null;

        var (declaration, local, dataKind) = ReadDeclaration(script);
        if (declaration is null) return null;
        if (slot.Capture is { } captured &&
            !slot.Stages.Contains(captured.Command) &&
            (!ReferenceEquals(captured.Command, slot.Producer) ||
                dataKind != ParsedDataKind.JsonLiteral && !(captured.StoredList && dataKind != ParsedDataKind.None)))
            return null;
        var witness = declaration.Witness;
        var shape = declaration.Shape;
        var boundedLoopOutput = false;
        if (shape is Shape.Record { LoopBindings.Count: > 0 } loopOutput)
        {
            if (loopOutput.LoopBindings.Any(hasLiveVariable)) return null;
            witness = new LoopOutputWitness(witness, watchStockProducer([], loopOutput.LoopBindings, null));
            boundedLoopOutput = true;
        }
        var groupedOutput = false;
        var projectedOutput = false;
        var sampledOutput = false;
        var rankedOutput = false;
        var filteredOutput = false;
        var mappedOutput = false;
        var expandedOutput = false;
        var teeCapture = slot.Capture is { Kind: CaptureKind.Tee };
        int? teeCount = null;
        var addedNotes = new HashSet<string>(Names);
        // Filtering or sorting retires exact positions, but every surviving row still comes from this set.
        var possibleNoteInputs = (shape as Shape.Record)?.ExactRows;
        foreach (var stage in slot.Stages)
        {
            if (shape is Shape.GroupLookup || stage.InvocationOperator != TokenKind.Unknown || stage.Redirections.Count != 0 ||
                stage.GetCommandName() is not { } nameOfStage ||
                findConsumer(nameOfStage, IsSourceCommand) is not CmdletInfo stock)
                return null;
            var isMutation = slot.Mutations?.Contains(stage) == true;
            var captureOption = slot.CaptureOptionFor(stage);
            if (captureOption is not null && stock.ImplementingType != (teeCapture ? typeof(TeeObjectCommand) : typeof(SelectObjectCommand)))
                return null;
            if (stock.ImplementingType == typeof(TeeObjectCommand))
            {
                if (isMutation || ReadTeeVariableArgument(stage) is null) return null;
                if (captureOption is not null)
                {
                    if (shape is not Shape.Record records || HasPromptPreferenceBefore(stage) ||
                        watchShouldProcess(witness, ConfirmImpact.Medium) is not { } preference) return null;
                    witness = preference;
                    teeCount = records.ExactRows?.Count;
                }
                // Tee passes through the same object occurrences in the same order.
            }
            else if (stock.ImplementingType == typeof(AddMemberCommand))
            {
                if (preamble is not null || !SourceRecordOutput.UsesBuiltinRecordCasts(script) ||
                    shape is not Shape.Record { MaxRecords: > 0 } noteInput || possibleNoteInputs is not { } rows ||
                    ReadNoteArguments(stage) is not { } note ||
                    note.PassThru == isMutation || !isMutation && note.Input is not null ||
                    ReadNotes(note, token) is not { } notes || SourceRecordOutput.AddStoredNotes(rows, notes, note.Force) is not { } updated)
                    return null;
                shape = noteInput with { Fields = updated.Record, ExactRows = noteInput.ExactRows is null ? null : updated.ExactRows };
                possibleNoteInputs = updated.ExactRows;
                addedNotes.UnionWith(notes.Members.Keys);
            }
            else if (isMutation) return null;
            else if (shape is Shape.Record recordShape && TryGroupStage(stock.ImplementingType, stage, recordShape) is { } group)
            {
                shape = group;
                possibleNoteInputs = null;
                groupedOutput = true;
            }
            else if (shape is Shape.Record input && stock.ImplementingType == typeof(SelectObjectCommand))
            {
                if (!CalculatedPipelineCompletion.TryReadSelectArguments(stage, out var arguments, captureOption) ||
                    ApplyRecordSelection(input, arguments) is not { } selected) return null;
                shape = selected;
                sampledOutput |= arguments.Rows.ChangesMembership;
                if (arguments is not { Properties: null, Exclude: null, Expand: null }) possibleNoteInputs = null;
                else if (possibleNoteInputs is not null && selected.ExactRows is { } rows) possibleNoteInputs = rows;
                projectedOutput |= arguments.Properties is not null || arguments.Exclude is not null ||
                    arguments.Expand is not null && !groupedOutput;
            }
            else if (shape is Shape.Record sortInput && stock.ImplementingType == typeof(SortObjectCommand) &&
                     ApplyIntegerSort(sortInput, stage, token) is { } ranked)
            {
                shape = ranked;
                possibleNoteInputs = ranked.ExactRows;
                rankedOutput = true;
            }
            else if (shape is Shape.Record filterInput && stock.ImplementingType == typeof(WhereObjectCommand) &&
                     ApplyLiteralFilter(filterInput, stage, token) is { } filtered)
            {
                shape = filtered;
                possibleNoteInputs = filtered.ExactRows;
                filteredOutput = true;
            }
            else if (shape is Shape.Record mapInput && stock.ImplementingType == typeof(ForEachObjectCommand) &&
                     CalculatedPipelineCompletion.ReadRecordMapTable(stage) is { } map)
            {
                if (preamble is not null || !SourceRecordOutput.UsesBuiltinRecordCasts(script) ||
                    SourceRecordOutput.ReadMappedRecord(map, mapInput.Fields, token) is not { } mapped) return null;
                shape = mapInput with { Fields = mapped, ExactRows = null };
                possibleNoteInputs = null;
                mappedOutput = true;
            }
            else if (shape is Shape.Record projectionInput && stock.ImplementingType == typeof(ForEachObjectCommand) &&
                     CalculatedPipelineCompletion.ReadForEachProjection(stage) is { } selector)
            {
                if (ApplyForEachProjection(projectionInput, (selector.Access, selector.IsMemberName), token, selector.IsParallel) is not { } expanded)
                    return null;
                if (selector.IsMemberName || selector.IsParallel)
                {
                    if (HasPromptPreferenceBefore(stage) ||
                        watchShouldProcess(witness, selector.IsParallel ? ConfirmImpact.Medium : ConfirmImpact.Low) is not { } preference)
                        return null;
                    witness = preference;
                }
                shape = expanded;
                possibleNoteInputs = null;
                expandedOutput = true;
            }
            else if (!CalculatedPipelineCompletion.IsPassThrough(stock.ImplementingType, stage))
            {
                return null;
            }
            else if (shape is Shape.Record passThrough)
            {
                // A filter or sort can change exact membership or order even if it retains the schema.
                shape = passThrough with { ExactRows = null };
            }
            witness = watchConsumer(witness, nameOfStage, stock.ImplementingType);
        }
        if (addedNotes.Count > 0)
        {
            if (watchNotes(witness, addedNotes.ToArray()) is not { } bound) return null;
            witness = bound;
        }
        if (slot.Consumer is { } consumer)
        {
            if (consumer.Command.InvocationOperator != TokenKind.Unknown || consumer.Command.Redirections.Count != 0 ||
                CalculatedPipelineCompletion.HasExplicitInput(consumer.Command) ||
                consumer.IsRecordMap && (preamble is not null || !SourceRecordOutput.UsesBuiltinRecordCasts(script)) ||
                consumer.Command.GetCommandName() is not { } consumerName ||
                findConsumer(consumerName, IsSourceCommand) is not CmdletInfo cmdlet ||
                !CalculatedPipelineCompletion.SupportsShapeConsumer(cmdlet.ImplementingType, consumer) ||
                slot.Capture is { Kind: CaptureKind.Pipeline } &&
                    cmdlet.ImplementingType != typeof(WhereObjectCommand) && cmdlet.ImplementingType != typeof(ForEachObjectCommand))
                return null;
            witness = watchConsumer(witness, consumerName, cmdlet.ImplementingType);
        }
        if (slot.Capture is { } variableSlot)
        {
            for (var i = 0; i < variableSlot.Bridges.Length; i++)
            {
                var bridge = variableSlot.Bridges[i];
                if (ResolveCaptureBridge(bridge, findConsumer, IsSourceCommand, variableSlot.Kind != CaptureKind.Pipeline,
                    terminal: i == variableSlot.Bridges.Length - 1) is not { } cmdlet) return null;
                witness = watchConsumer(witness, bridge.GetCommandName()!, cmdlet.ImplementingType);
            }
        }

        if (slot.Collection is { } collection)
        {
            if (ProjectCollection(shape, collection, witness, watchCollectionMethod, token) is not { } projected) return null;
            (shape, witness) = projected;
        }

        if (slot.Collection is null && slot.Capture is { StoredList: true } &&
            slot.Consumer is null && slot.IterationVariable is null && slot.RootIndex is null)
        {
            if (slot.IndexKey || slot.Quoted || slot.Path is { Count: > 0 }) return null;
            var listMembers = ReadClrCandidates(typeof(ArrayList), "OutVariable collection");
            // PowerShell reads a collection's own members before enumerating the items.
            return shape is Shape.Record { MaxRecords: > 0 } rows
                ? ReadFieldCandidates(rows.Fields, "OutVariable enumerated rows", listMembers)
                : listMembers is { Length: > 0 } ? listMembers : null;
        }

        if (shape is Shape.GroupLookup lookup)
        {
            if (slot.Consumer is not null || slot.IterationVariable is not null ||
                (IsMaterializedArray(slot.Producer) ? slot.RootIndex != 0 : slot.RootIndex is not null))
                return null;
            return ReadFieldCandidates(lookup.Fields, "Grouped lookup output");
        }

        if (shape is Shape.Record(var record, var maxRecords) output)
        {
            if (maxRecords <= 0) return null;
            var exactRank = rankedOutput && output.ExactRows is { Count: > 0 };
            var exactFilter = filteredOutput && output.ExactRows is { Count: > 0 };
            var storedList = slot.Collection is null && slot.Capture is { StoredList: true };
            var teeArray = teeCapture && teeCount > 1;
            var materialized = slot.Collection is { } collectionRead ? !collectionRead.AtCallback :
                storedList || (teeCapture ? teeArray : IsMaterializedArray(slot.Producer));
            // A string index addresses a scalar dictionary, not a possible array of dictionaries.
            if (teeCapture && slot.IndexKey && slot.RootIndex is null && slot.Consumer is null && slot.IterationVariable is null &&
                (teeArray || teeCount is null && maxRecords > 1)) return null;
            if ((boundedLoopOutput || slot.Collection is not null || slot is { Producer: null, LiteralAssignment: not null } ||
                    storedList || teeCapture || groupedOutput || projectedOutput || sampledOutput || exactRank || exactFilter || mappedOutput || expandedOutput ||
                    addedNotes.Count > 0 || dataKind != ParsedDataKind.None) &&
                slot.RootIndex is { } recordIndex &&
                (recordIndex >= maxRecords || (record.CaseSensitive || dataKind == ParsedDataKind.KeyedRecord && record.IsDictionary) &&
                    !materialized && (maxRecords == 1 || slot.Stages.Length != 0)))
                return null;
            // Member enumeration can change the meaning of later map/array indexes.
            if (slot.Path is { Count: > 0 } && slot.Collection?.AtCallback != true &&
                slot.Consumer?.IsMember != true && slot.IterationVariable is null &&
                (slot.RootIndex is { } rootIndex ? rootIndex >= maxRecords :
                    materialized || maxRecords != 1))
                return null;
            if ((storedList || teeArray || (sampledOutput || exactRank || exactFilter) && !record.IsDictionary ||
                    (expandedOutput || sampledOutput || slot.Collection is not null) && materialized) &&
                slot.RootIndex is { } position &&
                shape is Shape.Record { ExactRows: { } exactRows } &&
                position < exactRows.Count)
                record = exactRows[position];
            var origin = slot.Collection is not null ? "Collection record" :
                storedList ? "OutVariable rows" : teeCapture ? "Tee-Object capture" : slot.Capture is not null ? "Pipeline variable output" :
                addedNotes.Count > 0 ? "Note property output" : expandedOutput ? "Expanded record output" :
                mappedOutput ? "Mapped record output" : groupedOutput ? "Grouped record output" :
                exactRank ? "Ranked record output" : exactFilter ? "Filtered record output" : projectedOutput ? "Projected record output" :
                sampledOutput ? "Selected row output" : "Source record output";
            var collectionMembers = slot.RootIndex is null && slot.Path is null && !slot.IndexKey && slot.Consumer is null &&
                slot.IterationVariable is null && teeArray ? ReadClrCandidates(typeof(object[]), "Tee-Object capture array") :
                slot.Collection is { AtCallback: false } && slot.RootIndex is null && slot.Path is null
                    ? ReadClrCandidates(typeof(System.Collections.ObjectModel.Collection<PSObject>), "Collection method result") : null;
            return ReadFieldCandidates(record, origin, collectionMembers);
        }
        if (slot.IndexKey || slot.Quoted || slot.Path is { Count: > 0 }) return null;

        // Ask the SDK only about a typed null and an exact member prefix. Neither
        // the source producer nor an argument completer on the consumer can run here.
        if (shape is not Shape.Clr(var type) ||
            slot.IterationVariable is not null && type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type)) return null;
        return ReadClrCandidates(type, "Declared output");

        CompletionItem[] ReadClrCandidates(Type memberType, string origin)
        {
            var probe = $"([{memberType.FullName}]$null).";
            var typedRows = complete(probe + slot.Prefix, probe.Length + slot.Prefix.Length);
            return typedRows.Where(row => row.ReplacementIndex == probe.Length && row.ReplacementLength == slot.Prefix.Length &&
                    (row.Kind == CompletionKind.Property || slot.Consumer?.IsMember != false && row.Kind == CompletionKind.Method))
                .Select(row => row with
                {
                    ReplacementIndex = slot.Start,
                    ReplacementLength = slot.Length,
                    ToolTip = $"{origin}: {declaration.Path}\n{row.ToolTip}",
                    SourceDiskWitness = witness
                }).ToArray();
        }

        (Declaration? Declaration, bool Local, ParsedDataKind DataKind) ReadDeclaration(ScriptBlockAst script)
        {
            if (slot.Producer is { } leading &&
                (leading.InvocationOperator is not (TokenKind.Unknown or TokenKind.Ampersand) || leading.Redirections.Count != 0 ||
                 leading.CommandElements[0].Extent.EndOffset > slot.Start || EditorDraftScope.HasUncertainParameters(leading)))
                return default;
            if (slot.LiteralAssignment is { } assignment)
                return (preamble is null && ReadAssignedLiteral(script, assignment, token) is { } input
                    ? StockRecord(input, assignment.Right is TryStatementAst ? "draft try/catch assignment" :
                        SourceRecordOutput.GetEmittingLoop(assignment.Right) is not null ? "draft foreach assignment" :
                        SourceRecordOutput.IsControlFlowAssignment(assignment.Right) ? "draft conditional assignment" :
                        "literal draft records") : null, false, ParsedDataKind.None);
            if (slot.Producer is null)
                return (preamble is null && slot.Collection is { } inputCollection &&
                    ReadLiteralCollection(script, inputCollection, token) is { } literal ? StockRecord(literal, "literal array") : null,
                    false, ParsedDataKind.None);
            if (slot.Producer is not { CommandElements: [var name, ..] } producer)
                return default;

            var literalPipe = producer.Parent is PipelineAst p &&
                (ReferenceEquals(LiteralDataPipelineProducer(p), producer) || LiteralRecordPipelineInput(p) is not null);
            var filePipe = producer.Parent is PipelineAst fileSource && ReferenceEquals(WorkspaceTextPipelineProducer(fileSource), producer);
            if (mightBeLocal && preamble is null && !literalPipe && !filePipe && producer.InvocationOperator == TokenKind.Unknown &&
                name is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } bare &&
                ReadDraftDeclaration(script, slot, bare, tokens, errors, witnessDraftBinding, editor, token) is { } draft)
            {
                // Existing SDK inference (and custom completion) wins for same-buffer CLR declarations.
                if (draft.Shape is Shape.Clr && readNative().Length > 0) return default;
                return (draft, true, ParsedDataKind.None);
            }
            if (mightBeJson && preamble is null &&
                ReadLiteralJsonDeclaration(script, slot, name, tokens, errors, findConsumer, watchStockProducer, token) is { } json)
                return (json, false, ParsedDataKind.JsonLiteral);
            if (mightBeCsv && preamble is null &&
                ReadCsvDeclaration(script, slot, name, tokens, errors, request, findConsumer, watchStockProducer, dataWorkspace, token) is { } csv)
                return (csv, false, ParsedDataKind.Rows);
            if (mightBeStringData && preamble is null &&
                ReadStringDataDeclaration(script, slot, tokens, errors, request, findConsumer, watchStockProducer, dataWorkspace, token) is { } stringData)
                return (stringData, false, ParsedDataKind.KeyedRecord);
            if (mightBeDataFile && preamble is null && request is not null &&
                ReadWorkspaceDataDeclaration(script, slot, tokens, errors, request, findConsumer, watchStockProducer, dataWorkspace, token) is { } dataFile)
                return (dataFile, false, ParsedDataKind.KeyedRecord);
            if (mightBeLocal && preamble is null && literalPipe &&
                ReadLiteralRecordDeclaration(script, slot, name, tokens, errors, findConsumer, watchStockProducer, token) is { } record)
                return (record, false, ParsedDataKind.None);
            return (mightBeExternal && !literalPipe && !filePipe && request is not null
                ? resolve(request with { Caller = request.Caller with { Text = original }, CaretOffset = name.Extent.StartOffset }, slot.Variables)
                : null, false, ParsedDataKind.None);
        }

        Declaration StockRecord(SourceRecordOutput.Output value, string origin) =>
            new(ReadRecordShape(value), origin,
                new HashSet<string>(Names), watchStockProducer([], slot.Variables, null));

        bool IsSourceCommand(string candidate) => declaration.PossibleShadows.Contains(Unqualified(candidate)) ||
            HasSourceFunction(script, candidate);

        bool HasPromptPreferenceBefore(CommandAst stage) => script.Find(node =>
            node.Extent.StartOffset < stage.Extent.StartOffset && (node is VariableExpressionAst variable &&
                (CalculatedPipelineCompletion.SameVariableName(variable, "WhatIfPreference") ||
                 CalculatedPipelineCompletion.SameVariableName(variable, "ConfirmPreference")) ||
                node is NamedAttributeArgumentAst attribute && Names.Equals(attribute.ArgumentName, "SupportsShouldProcess")), true) is not null;

        CompletionItem[]? ReadFieldCandidates(SourceRecordOutput.Fields record, string origin, CompletionItem[]? preferred = null)
        {
            if (ResolvePath(record, slot.Path) is not SourceRecordOutput.Fields fields ||
                slot.IndexKey && !fields.IsDictionary) return null;
            // Native rows remain first for a draft. Never ask native completion to load a workspace module.
            var rows = preferred?.ToList() ?? (local && !slot.IndexKey && slot.Capture is null && slot.Collection is null
                ? readNative().Where(row => row.Kind is CompletionKind.Property or CompletionKind.Method &&
                row.ReplacementIndex == slot.Start && row.ReplacementLength == slot.Length).ToList() : []);
            var changed = false;
            foreach (var field in fields.Members.Keys.Order(Names).ThenBy(field => field, StringComparer.Ordinal))
            {
                if (!field.StartsWith(slot.Prefix, StringComparison.OrdinalIgnoreCase) ||
                    slot.Consumer?.IsMember == false && WildcardPattern.ContainsWildcardCharacters(field) ||
                    preferred?.Any(row => Names.Equals(row.ListItemText, field)) == true) continue;
                var insertion = !slot.IndexKey && !slot.Quoted && CalculatedPipelineCompletion.IsIdentifier(field) ?
                    field : IndexKeyCompletion.QuoteKey(field);
                var comparison = fields.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                var index = rows.FindIndex(row => row.Kind == CompletionKind.Property && row.ListItemText.Equals(field, comparison));
                if (index >= 0 && rows[index].CompletionText == insertion && addedNotes.Count == 0) continue;
                var candidate = new CompletionItem(insertion, field, $"{origin}: {declaration.Path}\n{field}",
                    slot.Start, slot.Length, CompletionKind.Property) { SourceDiskWitness = witness };
                // The SDK can return a matching property with an unescaped quote in its insertion.
                if (index >= 0) rows[index] = candidate;
                else rows.Add(candidate);
                changed = true;
            }
            return changed || preferred is { Length: > 0 } ? rows.ToArray() : null;
        }
    }

    private static bool IsMaterializedArray(CommandAst? producer) =>
        producer?.Parent is PipelineAst { Parent: StatementBlockAst { Parent: ArrayExpressionAst } };

    private static Declaration? ReadDraftDeclaration(ScriptBlockAst script, Slot slot, StringConstantExpressionAst name,
        Token[] tokens, ParseError[] errors, Func<string, IReadOnlyList<VariablePath>, IDefinitionDiskWitness?> witnessBinding,
        bool allowDeclaredType, CancellationToken token)
    {
        if (name.Value != name.Extent.Text || !CommandSignatureContext.IsBareName(name.Value) ||
            script.UsingStatements.Count != 0 || slot.Producer is not { Parent: PipelineAst pipeline } producer ||
            EditorDraftScope.FindInvocationBody(script, producer, tokens, errors, allowNamedBlocks: false) is not { } body ||
            FindProducerStatement(pipeline, body.Block) is not { } use ||
            body.Block.Traps is { Count: > 0 } || body.Scope.Attributes.Count != 0 ||
            (body.Scope.ParamBlock?.Parameters ?? (body.Scope.Parent as FunctionDefinitionAst)?.Parameters)?.Any(
                parameter => parameter.DefaultValue is not null) == true)
            return null;

        // Only declarative setup in this scope can precede the selected call. Opaque
        // commands, control flow and function/alias-provider writes can rebind it.
        foreach (var statement in body.Block.Statements.TakeWhile(statement => !ReferenceEquals(statement, use)))
        {
            token.ThrowIfCancellationRequested();
            if (WorkspaceModuleExports.IsLiteralInitializer(statement) ||
                statement is FunctionDefinitionAst definition && CommandSignatureContext.IsDeclarationIn(body.Block, definition,
                    CommandSignatureContext.GetFunctionNameToken(definition, tokens), tokens, errors, use.Extent.StartOffset, allowFilter: true))
                continue;
            return null;
        }

        if (CommandSignatureContext.FindDraftFunction(script, producer, name.Value, tokens, errors) is not { } function ||
            ReadShape(function.Body, script, allowDeclaredType, token) is not { } shape ||
            witnessBinding(name.Value, slot.Variables) is not { } witness)
            return null;
        return new(shape, $"{function.Name} in this draft", new HashSet<string>(Names), witness);
    }

    private static Slot? FindMember(ScriptBlockAst script, string text, int caret, bool inserted, Func<VariablePath, bool> hasLiveVariable)
    {
        var member = script.Find(node => node is MemberExpressionAst { Static: false, Member: StringConstantExpressionAst field } candidate &&
            candidate is not InvokeMemberExpressionAst && ReadWord(field, text, caret) is not null &&
            field.Extent.StartOffset == candidate.Expression.Extent.EndOffset + (candidate.NullConditional ? 2 : 1), true) as MemberExpressionAst;
        if (member?.Member is not StringConstantExpressionAst word || ReadWord(word, text, caret) is not { } span)
            return null;
        return FromReceiver(member, member.Expression, span.Start, inserted ? 0 : span.Length, span.Prefix, span.Quoted, hasLiveVariable);
    }

    private static Slot? FindIndexKey(ScriptBlockAst script, string text, int caret, ParseError[] errors,
        Func<VariablePath, bool> hasLiveVariable)
    {
        var matches = script.FindAll(node => node is IndexExpressionAst index &&
            IndexKeyCompletion.ReadLiteralSlot(text, index, caret, errors) is not null, true).Take(2).ToArray();
        if (matches is not [IndexExpressionAst access] ||
            IndexKeyCompletion.ReadLiteralSlot(text, access, caret, errors) is not { } span)
            return null;
        return FromReceiver(access, access.Target, span.Start, span.Length, span.Prefix, quoted: true, hasLiveVariable)
            is { } slot ? slot with { IndexKey = true } : null;
    }

    private static Slot? FromReceiver(ExpressionAst access, ExpressionAst current, int start, int length, string prefix,
        bool quoted, Func<VariablePath, bool> hasLiveVariable)
    {
        var path = new List<PathStep>();
        var scopeProbe = FollowReceiverSuffix(access);
        for (var depth = 0; depth < 12; depth++)
        {
            var receiver = CalculatedPipelineCompletion.UnwrapResultIndex(current);
            if (receiver is InvokeMemberExpressionAst invocation && FromCollectionMethod(invocation, scopeProbe, start, length,
                    prefix, quoted, RootPath(), ResultIndex(current), atCallback: false, hasLiveVariable) is { } result)
                return result;
            if (current is VariableExpressionAst collectionItem && SourceRecordOutput.IsPipelineItem(collectionItem) &&
                FromCollectionCallback(access, start, length, prefix, quoted, RootPath(), hasLiveVariable) is { } collection)
                return collection;
            if (ReferenceEquals(receiver, current) && receiver is VariableExpressionAst named &&
                FromPipelineVariable(access, named, start, length, prefix, quoted, hasLiveVariable) is { } pipelineVariable)
                return pipelineVariable with { Path = RootPath() };
            if (ReferenceEquals(receiver, current) && receiver is VariableExpressionAst iterationItem &&
                access is MemberExpressionAst loopMember && FindForEachInput(loopMember, iterationItem, hasLiveVariable) is { } loop)
                return new(loop.Producer, start, length, prefix, null, loop.Stages, quoted,
                    loop.SourceVariable, RootPath(), IterationVariable: iterationItem.VariablePath,
                    LiteralAssignment: loop.Literal, Mutations: loop.Mutations, Capture: loop.Capture, InputVariable: loop.InputVariable);

            if (receiver is VariableExpressionAst variable &&
                (ReadAssignedOutput(scopeProbe, variable, [], hasLiveVariable) ??
                    ReadStoredOutput(scopeProbe, variable, [], hasLiveVariable)) is { } assigned)
                return FromAssignment(assigned, start, length, prefix, null, quoted, RootPath(), ResultIndex(current));
            if (receiver is VariableExpressionAst storedCollection &&
                FromStoredCollectionResult(storedCollection, scopeProbe, start, length, prefix, quoted,
                    RootPath(), ResultIndex(current), hasLiveVariable) is { } savedCollection)
                return savedCollection;

            var expression = receiver is VariableExpressionAst ? null : CalculatedPipelineCompletion.ResultPipeline(receiver);
            if (expression is not null && FromPipeline(expression, expression.PipelineElements.Count) is { } output)
                return new(output.Producer, start, length, prefix, null, output.Stages, quoted,
                    Path: RootPath(), RootIndex: ResultIndex(current));
            if (expression is not null && FromAssignedInput(expression, expression.PipelineElements.Count, hasLiveVariable, scopeProbe,
                allowLiteral: expression.PipelineElements.Skip(1).OfType<CommandAst>().Any(CanFollowStoredRowStage)) is { } stored)
                return FromAssignment(stored, start, length, prefix, null, quoted, RootPath(), ResultIndex(current));

            switch (current)
            {
                case VariableExpressionAst item when
                    CalculatedPipelineCompletion.FindPipelineItemUse(item, access) is { } consumer &&
                    FromConsumer(consumer, start, length, prefix, quoted, hasLiveVariable) is { } input:
                    return input with { Path = RootPath() };
                case MemberExpressionAst { Static: false, Member: StringConstantExpressionAst property } field
                    when field is not InvokeMemberExpressionAst:
                    path.Add(new PathStep(property.Value, false));
                    current = field.Expression;
                    break;
                case IndexExpressionAst { Index: StringConstantExpressionAst key } dictionary:
                    path.Add(new PathStep(key.Value, true));
                    current = dictionary.Target;
                    break;
                case IndexExpressionAst { Index: ConstantExpressionAst { Value: int and >= 0 and var index } } sequence:
                    path.Add(new PathStep(null, true, index));
                    current = sequence.Target;
                    break;
                default:
                    return null;
            }
        }
        return null;

        IReadOnlyList<PathStep>? RootPath()
        {
            if (path.Count == 0) return null;
            return path.AsEnumerable().Reverse().ToArray();
        }
    }

    private static ExpressionAst FollowReceiverSuffix(ExpressionAst access)
    {
        // A member or index to the right of the caret does not run before the selected receiver.
        for (var depth = 0; depth < 12; depth++)
        {
            switch (access.Parent)
            {
                case MemberExpressionAst { Static: false, Member: StringConstantExpressionAst } member
                    when member is not InvokeMemberExpressionAst && ReferenceEquals(member.Expression, access):
                    access = member;
                    continue;
                case IndexExpressionAst { Index: ConstantExpressionAst } index when ReferenceEquals(index.Target, access):
                    access = index;
                    continue;
                default:
                    return access;
            }
        }
        return access;
    }

    private static int? ResultIndex(ExpressionAst expression) =>
        expression is IndexExpressionAst { Index: ConstantExpressionAst { Value: int and >= 0 and var index } } ? index : null;

    private static SourceRecordOutput.Value? ResolvePath(SourceRecordOutput.Fields root, IReadOnlyList<PathStep>? path)
    {
        SourceRecordOutput.Value? value = root;
        if (path is null) return value;
        foreach (var step in path)
        {
            value = ResolvePathStep(value, step);
            if (value is null) return null;
        }
        return value;
    }

    private static SourceRecordOutput.Value? ResolvePathStep(SourceRecordOutput.Value? value, PathStep step) =>
        step.Name is { } name ? SourceRecordOutput.ReadMember(value, name, step.IsIndex) : SourceRecordOutput.ReadIndex(value, step.Index);

    private static Slot? FindProperty(ScriptBlockAst script, string text, int caret, Func<VariablePath, bool> hasLiveVariable)
    {
        foreach (var word in script.FindAll(node => node is StringConstantExpressionAst ast &&
                     ast.Extent.StartOffset <= caret && ast.Extent.EndOffset >= caret, true).Cast<StringConstantExpressionAst>())
        {
            if (ReadWord(word, text, caret) is { } span &&
                CalculatedPipelineCompletion.FindShapeConsumer(word) is { IsMember: false } consumer &&
                FromConsumer(consumer, span.Start, span.Length, span.Prefix, span.Quoted, hasLiveVariable) is { } slot)
                return slot;
        }

        foreach (var command in script.FindAll(node => node is CommandAst ast &&
                     ast.Extent.StartOffset < caret && ast.Extent.EndOffset <= text.Length, true).Cast<CommandAst>())
        {
            if (command.CommandElements[^1] is CommandParameterAst { Argument: null } parameter && parameter.Extent.EndOffset < caret &&
                text.AsSpan(parameter.Extent.EndOffset, caret - parameter.Extent.EndOffset).IndexOfAnyExcept(' ', '\t') < 0 &&
                FromConsumer(new(command, parameter.ParameterName, IsMember: false, EmptySelector: parameter),
                    caret, 0, "", false, hasLiveVariable) is { } empty)
                return empty;
        }
        return null;
    }

    private static (int Start, int Length, string Prefix, bool Quoted)? ReadWord(StringConstantExpressionAst word, string text, int caret)
    {
        var start = word.Extent.StartOffset;
        var end = word.Extent.EndOffset;
        if (caret < start || caret > end) return null;
        if (word.StringConstantType == StringConstantType.BareWord && word.Value == word.Extent.Text &&
            CommandSignatureContext.IsBareName(word.Value))
            return (start, end - start, text[start..caret], false);
        if (word.StringConstantType == StringConstantType.SingleQuoted && start < caret && text[end - 1] == '\'')
            return (start, end - start, text[(start + 1)..Math.Min(caret, end - 1)].Replace("''", "'", StringComparison.Ordinal), true);
        return null;
    }

    private static Slot? FromConsumer(CalculatedPipelineCompletion.Consumer consumer, int start, int length, string prefix, bool quoted,
        Func<VariablePath, bool> hasLiveVariable, int? inputBoundary = null)
    {
        if (consumer.Command.Parent is not PipelineAst { Background: false } pipeline) return null;
        var end = inputBoundary ?? pipeline.PipelineElements.IndexOf(consumer.Command);
        if (end is < 1 or > 16) return null;
        if (FromPipeline(pipeline, end) is { } output)
            return new(output.Producer, start, length, prefix, consumer, output.Stages, quoted);
        return FromAssignedInput(pipeline, end, hasLiveVariable,
            allowLiteral: true, allowStoredCapture: inputBoundary is null) is { } input
            ? FromAssignment(input, start, length, prefix, consumer, quoted)
            : null;
    }

    private static Slot FromAssignment(AssignedOutput input, int start, int length, string prefix,
        CalculatedPipelineCompletion.Consumer? consumer, bool quoted, IReadOnlyList<PathStep>? path = null, int? index = null) =>
        new(input.Producer, start, length, prefix, consumer, input.Stages, quoted, input.Source, path, index,
            LiteralAssignment: input.Literal, Mutations: input.Mutations, Capture: input.Capture, InputVariable: input.InputVariable);

    private static AssignedOutput? FromAssignedInput(
        PipelineAst pipeline, int end, Func<VariablePath, bool> hasLiveVariable, Ast? scopeProbe = null, bool allowLiteral = false,
        bool allowStoredCapture = true)
    {
        if (pipeline.PipelineElements[0] is not CommandExpressionAst
                { Redirections.Count: 0, Expression: VariableExpressionAst receiver } ||
            ReadStages(pipeline, end) is not { } downstream)
            return null;
        return ReadAssignedOutput(scopeProbe ?? receiver, receiver, downstream, hasLiveVariable, allowLiteral) ??
            (allowStoredCapture ? ReadStoredOutput(scopeProbe ?? receiver, receiver, downstream, hasLiveVariable) : null);
    }

    private static (CommandAst Producer, CommandAst[] Stages)? FromPipeline(PipelineAst pipeline, int end)
    {
        if (LiteralRecordPipelineInput(pipeline) is { } records && ReadStages(pipeline, end) is { } projection)
            return (records.FirstStage, projection);
        var start = LiteralDataPipelineProducer(pipeline) is not null || WorkspaceTextPipelineProducer(pipeline) is not null ? 1 : 0;
        return end > start && pipeline.PipelineElements[start] is CommandAst producer &&
            ReadStages(pipeline, end, start) is { } stages ? (producer, stages) : null;
    }

    private static CommandAst[]? ReadStages(PipelineAst pipeline, int end, int start = 0) =>
        !pipeline.Background && end is >= 1 and <= 16 && pipeline.PipelineElements.Skip(start + 1).Take(end - start - 1)
            .All(stage => stage is CommandAst)
            ? pipeline.PipelineElements.Skip(start + 1).Take(end - start - 1).Cast<CommandAst>().ToArray() : null;

    internal static StatementAst? FindProducerStatement(PipelineAst pipeline, NamedBlockAst block, bool allowLiteralDataInput = false)
    {
        if (ReferenceEquals(pipeline.Parent, block)) return pipeline;
        if (pipeline.PipelineElements[0] is not CommandAst &&
            (!allowLiteralDataInput || LiteralDataPipelineProducer(pipeline) is null && LiteralRecordPipelineInput(pipeline) is null)) return null;
        if (FindDirectForEachProducer(pipeline, block) is { } loop) return loop;
        if (pipeline.Parent is AssignmentStatementAst
            {
                Operator: TokenKind.Equals, Left: VariableExpressionAst { VariablePath.IsUnqualified: true }
            } assignment && ReferenceEquals(assignment.Right, pipeline) && ReferenceEquals(assignment.Parent, block))
            return assignment;
        if (pipeline.Parent is ParenExpressionAst or StatementBlockAst { Parent: ArrayExpressionAst })
        {
            var expression = pipeline.Parent is ParenExpressionAst paren ? (ExpressionAst)paren : (ArrayExpressionAst)pipeline.Parent.Parent!;
            ExpressionAst receiver = expression;
            for (var depth = 0; depth < 12; depth++)
            {
                ExpressionAst? outer = receiver.Parent switch
                {
                    InvokeMemberExpressionAst method when ReferenceEquals(method.Expression, receiver) &&
                        ReadCollectionStep(method) is not null => method,
                    MemberExpressionAst { Static: false, Member: StringConstantExpressionAst } field
                        when field is not InvokeMemberExpressionAst && ReferenceEquals(field.Expression, receiver) => field,
                    IndexExpressionAst { Index: ConstantExpressionAst { Value: int and >= 0 }
                        or StringConstantExpressionAst } index when ReferenceEquals(index.Target, receiver) => index,
                    _ => null
                };
                if (outer is null)
                {
                    if (DraftMethodReceiver.FindBody(receiver) is { } body && ReferenceEquals(body.Block, block) &&
                        (!ReferenceEquals(receiver, expression) || block.Statements[body.Index] is AssignmentStatementAst))
                        return block.Statements[body.Index];
                    return null;
                }
                receiver = outer;
            }
        }
        return null;
    }

    private static Type? GetDeclaredType(ScriptBlockAst body, ScriptBlockAst? typeScope)
    {
        var attributes = body.ParamBlock?.Attributes.Where(attribute => attribute.TypeName.FullName is var name &&
            (Names.Equals(name, "OutputType") || Names.Equals(name, "OutputTypeAttribute") ||
             Names.Equals(name, "System.Management.Automation.OutputTypeAttribute"))).Take(2).ToArray();
        if (attributes is not [{ NamedArguments.Count: 0, PositionalArguments: [TypeExpressionAst literal] } attribute] ||
            typeScope?.Find(node => node is TypeDefinitionAst declared && (Names.Equals(declared.Name, "OutputType") ||
                Names.Equals(declared.Name, "OutputTypeAttribute") || Names.Equals(declared.Name, literal.TypeName.FullName)), true) is not null ||
            attribute.TypeName.GetReflectionAttributeType() != typeof(OutputTypeAttribute) ||
            literal.TypeName is not TypeName || MethodSignatureContext.ResolveType(literal.TypeName) is not { FullName: { } name } type ||
            !MethodSignatureContext.SupportsDraftReceiver(type) || type.IsArray || !type.IsVisible ||
            !name.Split('.').All(part => CommandSignatureContext.IsBareName(part)))
            return null;
        return type;
    }

    internal static Shape? ReadShape(ScriptBlockAst body, ScriptBlockAst? typeScope, bool allowDeclaredType, CancellationToken token) =>
        SourceRecordOutput.Read(body, token) is { } output ? ReadRecordShape(output) :
        allowDeclaredType && GetDeclaredType(body, typeScope) is { } type ? new Shape.Clr(type) : null;

    private static Shape.Record ReadRecordShape(SourceRecordOutput.Output output) =>
        new(output.Record, output.MaxRecords) { ExactRows = output.ExactRows, LoopBindings = output.LoopBindings };

    private sealed record LoopOutputWitness(IDefinitionDiskWitness Source, IDefinitionDiskWitness Bindings) : IDefinitionDiskWitness
    {
        public async Task<bool> IsCurrentAsync(CancellationToken token) =>
            await Source.IsCurrentAsync(token).ConfigureAwait(false) && await Bindings.IsCurrentAsync(token).ConfigureAwait(false);
    }

    internal abstract record Shape
    {
        internal sealed record Clr(Type Type) : Shape;
        internal sealed record Record(SourceRecordOutput.Fields Fields, int MaxRecords) : Shape
        {
            internal IReadOnlyList<SourceRecordOutput.Fields>? ExactRows { get; init; }
            internal IReadOnlyList<VariablePath> LoopBindings { get; init; } = [];
        }
        internal sealed record GroupLookup(SourceRecordOutput.Fields Fields) : Shape;
    }
    internal sealed record Declaration(Shape Shape, string Path, IReadOnlySet<string> PossibleShadows,
        IDefinitionDiskWitness Witness);
    private sealed record Slot(CommandAst? Producer, int Start, int Length, string Prefix, CalculatedPipelineCompletion.Consumer? Consumer,
        CommandAst[] Stages, bool Quoted, VariablePath? Receiver = null, IReadOnlyList<PathStep>? Path = null, int? RootIndex = null,
        VariablePath? IterationVariable = null, bool IndexKey = false, AssignmentStatementAst? LiteralAssignment = null,
        CommandAst[]? Mutations = null, RecordCapture? Capture = null, CollectionRead? Collection = null, VariablePath? InputVariable = null)
    {
        internal IReadOnlyList<VariablePath> Variables =>
            new[] { Receiver, IterationVariable, Capture?.InputVariable, Collection?.ResultVariable, InputVariable }.OfType<VariablePath>().ToArray();

        internal CommandParameterAst? CaptureOptionFor(CommandAst command) =>
            Capture is { } capture && ReferenceEquals(capture.Command, command) ? capture.Parameter : null;
    }
    private readonly record struct PathStep(string? Name, bool IsIndex, int Index = 0);
}
