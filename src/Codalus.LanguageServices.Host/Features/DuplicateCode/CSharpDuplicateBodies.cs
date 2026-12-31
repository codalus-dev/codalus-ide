using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Codalus.LanguageServices.Host.Features.DuplicateCode;

/// <summary>
/// The bodies of a C# file as <see cref="DuplicateFinder"/> compares them. From the syntax alone: the search reads every
/// file of a solution, and binding them would take minutes.
/// </summary>
internal static class CSharpDuplicateBodies
{
    /// <summary>The bodies with statements: members, accessors, and a file's top-level statements. <paramref name="source"/> says what each is known by.</summary>
    public static IEnumerable<DuplicateBody> Of(SyntaxNode root, Func<SyntaxNode, object> source, CancellationToken cancellationToken)
    {
        if (root is not CompilationUnitSyntax unit)
        {
            yield break;
        }

        if (unit.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement).ToList() is { Count: > 0 } statements)
        {
            yield return Body(source(unit), statements);
        }

        // Down to the members' bodies only: what is in them (lambdas, local functions) is part of theirs.
        foreach (var node in unit.DescendantNodes(n => n is not (BlockSyntax or ExpressionSyntax or ParameterListSyntax or AttributeListSyntax or GlobalStatementSyntax)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is BlockSyntax { Parent: BaseMethodDeclarationSyntax or AccessorDeclarationSyntax } block)
            {
                yield return Body(source(block.Parent!), block.Statements);
            }
        }
    }

    private static DuplicateBody Body(object source, IReadOnlyList<StatementSyntax> statements)
    {
        var lines = new List<DuplicateLine?>();
        var lists = 0;
        AddList(statements, lines, ref lists);
        return new DuplicateBody(source, lines!);
    }

    private static void AddList(IReadOnlyList<StatementSyntax> statements, List<DuplicateLine?> lines, ref int lists)
    {
        var list = lists++;
        foreach (var statement in statements)
        {
            if (statement is BlockSyntax block)
            {
                AddList(block.Statements, lines, ref lists); // a bare block
                continue;
            }

            if (statement is EmptyStatementSyntax)
            {
                continue;
            }

            var index = lines.Count;
            lines.Add(null); // its own line comes before those in it, which say where it ends
            var hash = new DuplicateHash();
            AddTokens(statement, hash, lines, ref lists);
            lines[index] = hash.ToLine(list, lines.Count - 1, statement.SpanStart, statement.Span.End);
        }
    }

    /// <summary>The statement's own tokens into its hashes, and the statements in it as lines after it.</summary>
    private static void AddTokens(SyntaxNode node, DuplicateHash hash, List<DuplicateLine?> lines, ref int lists)
    {
        foreach (var child in node.ChildNodesAndTokens())
        {
            if (child.AsNode() is { } inner)
            {
                switch (inner)
                {
                    case BlockSyntax block:
                        hash.Add((int)SyntaxKind.Block);
                        AddList(block.Statements, lines, ref lists);
                        break;
                    case StatementSyntax single:
                        // if (x) return; as if (x) { return; }
                        hash.Add((int)SyntaxKind.Block);
                        AddList([single], lines, ref lists);
                        break;
                    case SwitchSectionSyntax section:
                        foreach (var label in section.Labels)
                        {
                            AddTokens(label, hash, lines, ref lists);
                        }

                        AddList(section.Statements, lines, ref lists);
                        break;
                    default:
                        AddTokens(inner, hash, lines, ref lists);
                        break;
                }

                continue;
            }

            var token = child.AsToken();
            if (token.IsKind(SyntaxKind.IdentifierToken))
            {
                hash.AddName(token.RawKind, token.ValueText, IsVariable(token));
            }
            else if (IsLiteral(token))
            {
                hash.AddLiteral(token.RawKind, token.Text);
            }
            else
            {
                hash.Add(token.RawKind);
            }
        }
    }

    private static bool IsLiteral(SyntaxToken token) => token.Kind() is SyntaxKind.NumericLiteralToken or SyntaxKind.CharacterLiteralToken
        or SyntaxKind.StringLiteralToken or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken
        or SyntaxKind.Utf8StringLiteralToken or SyntaxKind.Utf8SingleLineRawStringLiteralToken or SyntaxKind.Utf8MultiLineRawStringLiteralToken
        or SyntaxKind.InterpolatedStringTextToken;

    /// <summary>
    /// Whether the name is one that a copy may have changed: a variable, parameter or field. The members a statement calls
    /// and the types it names say what it does, so they stay; so does a name before a dot that is written as a type's.
    /// </summary>
    private static bool IsVariable(SyntaxToken token) => token.Parent switch
    {
        VariableDeclaratorSyntax or SingleVariableDesignationSyntax or ForEachStatementSyntax or CatchDeclarationSyntax or ParameterSyntax
            or LocalFunctionStatementSyntax or LabeledStatementSyntax or FromClauseSyntax or LetClauseSyntax or JoinClauseSyntax
            or JoinIntoClauseSyntax or QueryContinuationSyntax => true,
        IdentifierNameSyntax name => name.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == name => false,
            MemberAccessExpressionSyntax => !char.IsUpper(token.ValueText.TrimStart('@') is { Length: > 0 } text ? text[0] : '_'),
            MemberBindingExpressionSyntax or InvocationExpressionSyntax or NameColonSyntax or NameEqualsSyntax or QualifiedNameSyntax or AliasQualifiedNameSyntax => false,
            AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment when assignment.Left == name => false,
            _ => !SyntaxFacts.IsInTypeOnlyContext(name),
        },
        _ => false,
    };

    /// <summary>The name a type or member declares; null for any other node.</summary>
    public static string? NameOf(SyntaxNode node) => node switch
    {
        BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
        MethodDeclarationSyntax method => method.Identifier.ValueText,
        ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
        DestructorDeclarationSyntax destructor => "~" + destructor.Identifier.ValueText,
        OperatorDeclarationSyntax @operator => "operator " + @operator.OperatorToken.ValueText,
        ConversionOperatorDeclarationSyntax conversion => "operator " + conversion.Type,
        PropertyDeclarationSyntax property => property.Identifier.ValueText,
        IndexerDeclarationSyntax => "this[]",
        EventDeclarationSyntax @event => @event.Identifier.ValueText,
        _ => null,
    };
}
