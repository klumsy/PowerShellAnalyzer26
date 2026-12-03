using System.Management.Automation;
using System.Management.Automation.Language;
using System.Xml;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class DraftObjectMemberCompletion
{
    internal static bool MightContainXml(string source) => source.Contains("[xml]", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("[System.Xml.XmlDocument]", StringComparison.OrdinalIgnoreCase);

    internal static CompletionItem[]? CompleteXml(string source, int caret, WorkspaceCompletionRequest? workspace,
        Func<VariablePath, bool> hasLiveVariable, Func<CompletionItem[]> readNative,
        Func<string, Func<string, bool>, CommandInfo?> findCommand, SourceOutputCompletion.StockProducerWitness watchBinding,
        SourceOutputCompletion.DataWorkspaceContext dataWorkspace,
        Func<IDefinitionDiskWitness, IReadOnlyList<string>, IDefinitionDiskWitness?> watchXmlMembers, CancellationToken token)
    {
        if (source.Length > 65_536 || caret < 2 || caret > source.Length || !MightContainXml(source) ||
            !source.AsSpan(0, caret).Contains('.') ||
            SourceOutputCompletion.ParseOutputSource(source, mightBeLiteralData: true, out _, out var errors) is not { } script ||
            script.UsingStatements.Count != 0 || script.Find(node => node is TypeDefinitionAst type &&
                (Names.Equals(type.Name, "xml") || Names.Equals(type.Name, "XmlDocument")), true) is not null ||
            (errors.Length != 0 && !(errors is [{ ErrorId: "MissingPropertyName", Extent: var error }] &&
                error.StartOffset == caret && error.EndOffset == caret)))
            return null;

        var matches = script.FindAll(node => node is MemberExpressionAst { Static: false } member &&
            member is not InvokeMemberExpressionAst && ReadMemberSlot(source, caret, errors, member) is not null, true).Take(2).ToArray();
        if (matches is not [MemberExpressionAst access] || ReadMemberSlot(source, caret, errors, access) is not { } slot)
            return null;

        IDefinitionDiskWitness? witness = null;
        var observedNames = new HashSet<string>(Names);
        var origin = "literal document";
        if (Visit(access.Expression, 0) is not { Length: 1 } selection || !IsXmlContainer(selection[0])) return null;
        var fields = XmlMembers(selection[0]).Where(field => field.Key.StartsWith(slot.Prefix, StringComparison.OrdinalIgnoreCase) &&
            field.Any(IsNamedXmlMember))
            .Take(129).ToArray();
        if (fields.Length is 0 or > 128 || witness is null) return null;
        observedNames.UnionWith(fields.Select(field => field.Key));
        var guarded = watchXmlMembers(witness, observedNames.ToArray());
        if (guarded is null) return null;

        var adapted = fields.OrderBy(field => field.Key, Names).Select(field => new CompletionItem(
            !slot.Quoted && IsBare(field.Key) ? field.Key : $"'{CodeGeneration.EscapeSingleQuotedStringContent(field.Key)}'",
            field.Key, $"XML {(field.All(node => node is XmlAttribute) ? "attribute" : "element")} in {origin}" +
            (field.Count() > 1 ? $" ({field.Count()} nodes)" : ""), slot.Start, slot.Length, CompletionKind.Property)
            { SourceDiskWitness = guarded }).ToArray();
        // Keep native methods and properties that apply to the same slot. Prefer the witnessed adapted property on a name collision.
        var shadowed = adapted.Select(item => item.ListItemText).ToHashSet(Names);
        return [.. adapted, .. readNative().Where(item =>
            item.Kind is CompletionKind.Property or CompletionKind.Method && item.ReplacementIndex == slot.Start &&
            item.ReplacementLength == slot.Length && !shadowed.Contains(item.ListItemText.TrimEnd('(')))];

        XmlNode[]? Visit(ExpressionAst expression, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth == 16) return null;
            switch (expression)
            {
                case ParenExpressionAst { Pipeline: PipelineAst { Background: false,
                    PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } child] } }:
                    return Visit(child.Expression, depth + 1);
                case VariableExpressionAst { Splatted: false } variable when !hasLiveVariable(variable.VariablePath):
                    return ReadXmlInitializer(access, variable) is { } argument ? ReadDocument(argument, [variable.VariablePath]) : null;
                case ConvertExpressionAst cast when IsXmlType(cast.Type.TypeName):
                    return ReadDocument(cast.Child, []);
                case MemberExpressionAst { Static: false, Member: StringConstantExpressionAst member } read
                    when read is not InvokeMemberExpressionAst && !Reserved.Contains(member.Value):
                    if (Visit(read.Expression, depth + 1) is not { Length: 1 } parent || !IsXmlContainer(parent[0])) return null;
                    observedNames.Add(member.Value);
                    return XmlMembers(parent[0]).FirstOrDefault(field => Names.Equals(field.Key, member.Value))?.ToArray();
                case IndexExpressionAst { Index: ConstantExpressionAst { Value: int index } } indexed when index >= 0:
                    return Visit(indexed.Target, depth + 1) is { Length: > 1 } array && index < array.Length ? [array[index]] : null;
                default:
                    return null;
            }
        }

        XmlNode[]? ReadDocument(ExpressionAst input, IReadOnlyList<VariablePath> receivers)
        {
            string text;
            if (input is StringConstantExpressionAst { StringConstantType: StringConstantType.SingleQuoted or
                StringConstantType.SingleQuotedHereString or StringConstantType.DoubleQuoted or StringConstantType.DoubleQuotedHereString } literal)
            {
                text = literal.Value;
                witness = watchBinding([], receivers, null);
            }
            else if (workspace is not null && SourceOutputCompletion.ReadWorkspaceXml(script, input, workspace, receivers,
                findCommand, watchBinding, dataWorkspace, token) is { } file)
                (text, origin, witness) = file;
            else return null;

            if (text.Length is 0 or > 65_536) return null;
            try
            {
                using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65_536
                });
                var doc = new XmlDocument { XmlResolver = null };
                doc.Load(reader);
                return doc.DocumentElement is null ? null : [doc];
            }
            catch (XmlException) { return null; }
        }
    }

    // Less useful adapter members still occupy their real indexes if they share a name with an element.
    private static IEnumerable<IGrouping<string, XmlNode>> XmlMembers(XmlNode node) =>
        (node.Attributes?.Cast<XmlNode>() ?? []).Concat(node.ChildNodes.Cast<XmlNode>().Where(child => child is not XmlWhitespace))
        .Where(member => !Reserved.Contains(member.LocalName))
        .GroupBy(member => member.LocalName, Names);

    private static bool IsNamedXmlMember(XmlNode node) => node is XmlElement ||
        node is XmlAttribute { NamespaceURI: not "http://www.w3.org/2000/xmlns/" };

    private static bool IsXmlContainer(XmlNode node) => node is XmlDocument ||
        node is XmlElement && (node.Attributes?.Count > 0 || node.HasChildNodes &&
            !(node.ChildNodes.Count == 1 && node.FirstChild is XmlText));

    private static bool IsXmlType(ITypeName type) => Names.Equals(type.FullName, "xml") || Names.Equals(type.FullName, "System.Xml.XmlDocument");

    private static ExpressionAst? ReadXmlInitializer(ExpressionAst access, VariableExpressionAst receiver)
    {
        if (LocalName(receiver) is not { } name || DraftMethodReceiver.FindBody(access) is not { } body ||
            (body.Scope.ParamBlock?.Parameters ?? body.Function?.Parameters)?.Any(parameter => Names.Equals(LocalName(parameter.Name), name)) == true ||
            body.Scope.Find(node => node is ConvertExpressionAst { Child: VariableExpressionAst variable, Parent: AssignmentStatementAst assignment } constraint &&
                ReferenceEquals(assignment.Left, constraint) && Names.Equals(LocalName(variable), name) && !IsXmlType(constraint.Type.TypeName), false) is not null)
            return null;

        for (var i = body.Index - 1; i >= 0 && body.Index - i <= 16; i--)
        {
            if (body.Block.Statements[i] is FunctionDefinitionAst { IsWorkflow: false }) continue;
            if (body.Block.Statements[i] is not AssignmentStatementAst { Operator: TokenKind.Equals,
                Right: CommandExpressionAst { Redirections.Count: 0 } value } assignment) return null;
            if (assignment.Left is ConvertExpressionAst { Child: VariableExpressionAst typed } type &&
                Names.Equals(LocalName(typed), name) && IsXmlType(type.Type.TypeName))
                return value.Expression;
            if (assignment.Left is not VariableExpressionAst target || LocalName(target) is not { } targetName) return null;
            if (Names.Equals(targetName, name))
                return value.Expression is ConvertExpressionAst cast && IsXmlType(cast.Type.TypeName) ? cast.Child : null;
            if (value.Expression is not ConstantExpressionAst) return null;
        }
        return null;
    }
}
