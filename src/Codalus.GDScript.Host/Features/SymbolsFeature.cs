using Codalus.GDScript.Host.Project;
using Codalus.GDScript.Host.Semantics;
using Codalus.LanguageServices.Protocol;
using LspSymbolKind = Codalus.LanguageServices.Protocol.SymbolKind;

namespace Codalus.GDScript.Host.Features;

/// <summary>A script's outline (its members, inner classes and their members) and the project's symbols by name.</summary>
internal static class SymbolsFeature
{
    private const int MaxWorkspaceSymbols = 500;

    public static DocumentSymbol[] Document(ScriptAnalysis script) =>
        script.Tree is null ? [] : [.. Members(script, script.Tree)];

    private static IEnumerable<DocumentSymbol> Members(ScriptAnalysis script, ClassNode @class)
    {
        foreach (var member in @class.Members)
        {
            if (member.Type == ClassNode.Member.MemberType.EnumValue)
            {
                continue; // unnamed enums' values: under their enum
            }

            if (Resolver.MemberSymbol(script, @class, member) is not { NameNode: { } name, Node: { } node } symbol || !Syntax.HasOffsets(node) || !Syntax.HasOffsets(name))
            {
                if (member.Type == ClassNode.Member.MemberType.Enum && member.MEnum is { Identifier: null } unnamed && Syntax.HasOffsets(unnamed))
                {
                    yield return Symbol(script, "enum", LspSymbolKind.Enum, unnamed, unnamed, EnumValues(script, unnamed));
                }

                continue;
            }

            var children = node switch
            {
                ClassNode inner => [.. Members(script, inner)],
                EnumNode @enum => EnumValues(script, @enum),
                _ => null,
            };
            yield return Symbol(script, symbol.Name, KindOf(symbol.Kind), node, name, children) with { Detail = Detail(script, node) };
        }
    }

    private static DocumentSymbol[] EnumValues(ScriptAnalysis script, EnumNode @enum) =>
    [
        .. @enum.Values
            .Where(v => v.Identifier is { } id && Syntax.HasOffsets(id))
            .Select(v => Symbol(script, v.Identifier!.Name, LspSymbolKind.EnumMember, v.Identifier!, v.Identifier!, null)),
    ];

    private static DocumentSymbol Symbol(ScriptAnalysis script, string name, int kind, Node node, Node selection, DocumentSymbol[]? children) =>
        new(name, kind, script.Text.RangeOf(node.StartOffset, Math.Max(node.EndOffset, selection.EndOffset)), script.Text.RangeOf(selection.StartOffset, selection.EndOffset))
        {
            Children = children is { Length: > 0 } ? children : null,
        };

    private static string? Detail(ScriptAnalysis script, Node node)
    {
        string? Text(Node? n) => n is not null && Syntax.HasOffsets(n) ? script.Text.Text[n.StartOffset..n.EndOffset] : null;
        return node switch
        {
            FunctionNode function => $"({string.Join(", ", function.Parameters.Select(p => Text(p)))})" + (function.ReturnType is { } type ? " -> " + Describe.TypeText(script, type) : string.Empty),
            AssignableNode { DatatypeSpecifier: { } specifier } => Describe.TypeText(script, specifier),
            _ => null,
        };
    }

    public static int KindOf(Semantics.SymbolKind kind) => kind switch
    {
        Semantics.SymbolKind.Function => LspSymbolKind.Method,
        Semantics.SymbolKind.Variable => LspSymbolKind.Field,
        Semantics.SymbolKind.Constant => LspSymbolKind.Constant,
        Semantics.SymbolKind.Signal => LspSymbolKind.Event,
        Semantics.SymbolKind.Enum => LspSymbolKind.Enum,
        Semantics.SymbolKind.EnumValue => LspSymbolKind.EnumMember,
        _ => LspSymbolKind.Class,
    };

    /// <summary>The projects' <c>class_name</c>s, classes and members whose names match <paramref name="query"/> (in order, ignoring case).</summary>
    public static SymbolInformation[] Workspace(IEnumerable<GodotProject> projects, string query, CancellationToken cancellationToken)
    {
        var result = new List<SymbolInformation>();
        foreach (var project in projects)
        {
            foreach (var script in project.Scripts(cancellationToken))
            {
                if (script.Tree is not { } tree)
                {
                    continue;
                }

                var uri = DocumentUris.FromPath(script.Path);
                if (script.ClassName is { } className && Matches(className, query) && tree.Identifier is { } id)
                {
                    result.Add(new SymbolInformation(className, LspSymbolKind.Class, new Location(uri, script.Text.RangeOf(id.StartOffset, id.EndOffset))) { ContainerName = script.ResPath });
                }

                foreach (var (node, _) in Syntax.Descendants(tree))
                {
                    if (node is not ClassNode @class)
                    {
                        continue;
                    }

                    var container = @class.Outer is null ? script.ClassName ?? script.ResPath : ScriptTypes.QualifiedName(@class);
                    foreach (var symbol in Resolver.OwnMembers(script, @class))
                    {
                        if (symbol.NameNode is { } name && Syntax.HasOffsets(name) && Matches(symbol.Name, query))
                        {
                            result.Add(new SymbolInformation(symbol.Name, KindOf(symbol.Kind), new Location(uri, script.Text.RangeOf(name.StartOffset, name.EndOffset))) { ContainerName = container });
                            if (result.Count >= MaxWorkspaceSymbols)
                            {
                                return [.. result];
                            }
                        }
                    }
                }
            }
        }

        return [.. result];
    }

    /// <summary>Whether <paramref name="query"/>'s characters appear in <paramref name="name"/> in order, ignoring case.</summary>
    public static bool Matches(string name, string query)
    {
        var i = 0;
        foreach (var c in name)
        {
            if (i < query.Length && char.ToUpperInvariant(c) == char.ToUpperInvariant(query[i]))
            {
                i++;
            }
        }

        return i == query.Length;
    }
}
