using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace Codalus.LanguageServices.Host.Features.DuplicateCode;

/// <summary>
/// The bodies of a Visual Basic file as <see cref="DuplicateFinder"/> compares them, as <see cref="CSharpDuplicateBodies"/>
/// does for C#. Only when <see cref="VisualBasicPart.IsAvailable"/> says so.
/// </summary>
internal static class VisualBasicDuplicateBodies
{
    public static IEnumerable<DuplicateBody> Of(SyntaxNode root, Func<SyntaxNode, object> source, CancellationToken cancellationToken)
    {
        foreach (var block in root.DescendantNodes(n => n is not (MethodBlockBaseSyntax or ExpressionSyntax)).OfType<MethodBlockBaseSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var lines = new List<DuplicateLine?>();
            var lists = 0;
            AddList(block.Statements, lines, ref lists);
            yield return new DuplicateBody(source(block), lines!);
        }
    }

    private static void AddList(IEnumerable<StatementSyntax> statements, List<DuplicateLine?> lines, ref int lists)
    {
        var list = lists++;
        foreach (var statement in statements)
        {
            var index = lines.Count;
            lines.Add(null);
            var hash = new DuplicateHash();
            AddTokens(statement, hash, lines, ref lists);
            lines[index] = hash.ToLine(list, lines.Count - 1, statement.SpanStart, statement.Span.End);
        }
    }

    /// <summary>The statement's own tokens (a block's: those of its first and last line, and of its Else and Catch lines), and the statements in it as lines after it.</summary>
    private static void AddTokens(SyntaxNode node, DuplicateHash hash, List<DuplicateLine?> lines, ref int lists)
    {
        List<StatementSyntax>? inside = null;
        foreach (var child in node.ChildNodesAndTokens())
        {
            // A block's own lines (If, Next, End Using) are statements to the parser, but not executable ones.
            if (child.AsNode() is ExecutableStatementSyntax statement)
            {
                (inside ??= []).Add(statement);
                continue;
            }

            if (child.AsNode() is { } inner)
            {
                AddInside(ref lists);
                AddTokens(inner, hash, lines, ref lists);
                continue;
            }

            var token = child.AsToken();
            if (token.IsKind(SyntaxKind.IdentifierToken))
            {
                hash.AddName(token.RawKind, token.ValueText.ToLowerInvariant(), IsVariable(token)); // Visual Basic's names have no case
            }
            else if (token.Kind() is SyntaxKind.StringLiteralToken or SyntaxKind.IntegerLiteralToken or SyntaxKind.FloatingLiteralToken or SyntaxKind.DecimalLiteralToken
                or SyntaxKind.DateLiteralToken or SyntaxKind.CharacterLiteralToken or SyntaxKind.InterpolatedStringTextToken)
            {
                hash.AddLiteral(token.RawKind, token.Text);
            }
            else
            {
                hash.Add(token.RawKind);
            }
        }

        AddInside(ref lists);

        void AddInside(ref int lists)
        {
            if (inside is not null)
            {
                hash.Add(-1);
                AddList(inside, lines, ref lists);
                inside = null;
            }
        }
    }

    private static bool IsVariable(SyntaxToken token) => token.Parent switch
    {
        ModifiedIdentifierSyntax => true,
        IdentifierNameSyntax name => name.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == name => false,
            MemberAccessExpressionSyntax => !(token.ValueText.Length > 0 && char.IsUpper(token.ValueText[0])),
            InvocationExpressionSyntax or NameColonEqualsSyntax or QualifiedNameSyntax or NamedFieldInitializerSyntax => false,
            _ => !SyntaxFacts.IsInTypeOnlyContext(name),
        },
        _ => false,
    };

    /// <summary>The name a type or member declares; null for any other node.</summary>
    public static string? NameOf(SyntaxNode node) => node switch
    {
        TypeBlockSyntax type => type.BlockStatement.Identifier.ValueText,
        MethodBlockSyntax method => method.SubOrFunctionStatement.Identifier.ValueText,
        ConstructorBlockSyntax => "New",
        OperatorBlockSyntax @operator => "Operator " + @operator.OperatorStatement.OperatorToken.ValueText,
        PropertyBlockSyntax property => property.PropertyStatement.Identifier.ValueText,
        EventBlockSyntax @event => @event.EventStatement.Identifier.ValueText,
        _ => null,
    };
}
