using System.Text;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeRefactorings;
using Microsoft.CodeAnalysis.Text;
using RoslynCodeAction = Microsoft.CodeAnalysis.CodeActions.CodeAction;
using TextEdit = Codalus.LanguageServices.Protocol.TextEdit;

namespace Codalus.LanguageServices.Host.Features.DuplicateCode;

/// <summary>
/// <c>codalus/extractDuplicate</c> (M86, ADR 0165): the code of one place moved into a method, called there and at every other place that
/// does the same. Roslyn's Extract Method runs on each place by itself: a place whose method comes out the same but for its
/// parameters' and variables' names has the right call already, with its own arguments, and only the first one's method is kept.
/// </summary>
internal static class ExtractDuplicateFeature
{
    private const string Provider = "ExtractMethodCodeRefactoringProvider";

    /// <summary>What Extract Method made of a place: the call that replaces it, and the method written after its member.</summary>
    private sealed record Extracted(SyntaxNode Method, SemanticModel Model, TextSpan Span, int InsertAt, TextSpan Call, TextSpan Insertion, SourceText Text, INamedTypeSymbol Type)
    {
        public string Name { get; } = Method.DescendantTokens().Select(t => (Token: t, Symbol: Model.GetDeclaredSymbol(t.Parent!)))
            .First(t => t.Symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary }).Symbol!.Name;

        /// <summary>The text of <paramref name="span"/> with the new method called <paramref name="name"/>.</summary>
        public string Render(TextSpan span, string current, string name)
        {
            var text = new StringBuilder();
            var at = span.Start;
            foreach (var token in Model.SyntaxTree.GetRoot().DescendantTokens(span).Where(t => span.Contains(t.Span) && t.ValueText == current && t.Parent is not null && IsNamed(t.Parent)))
            {
                text.Append(Text.ToString(TextSpan.FromBounds(at, token.SpanStart))).Append(name);
                at = token.Span.End;
            }

            return text.Append(Text.ToString(TextSpan.FromBounds(at, span.End))).ToString();
        }

        private bool IsNamed(SyntaxNode node) => (Model.GetDeclaredSymbol(node) ?? Model.GetSymbolInfo(node).Symbol) is IMethodSymbol;
    }

    public static async Task<ExtractDuplicateResult> ExtractAsync(Document document, ExtractDuplicateParams p, Func<string, int?> versionOf, CancellationToken cancellationToken)
    {
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var places = p.Places.Select(_ => ExtractDuplicateStates.OtherType).ToArray();
        if (await OfAsync(document, text, Positions.ToSpan(text, p.Places[0].Range), p.Options, cancellationToken).ConfigureAwait(false) is not { } first)
        {
            places[0] = ExtractDuplicateStates.Unsupported;
            return new ExtractDuplicateResult(null, string.Empty, string.Empty, places, false);
        }

        var name = p.Name ?? first.Name;
        places[0] = ExtractDuplicateStates.Replaced;
        var changes = new List<TextChange>
        {
            new(first.Span, first.Render(first.Call, first.Name, name)),
            new(new TextSpan(first.InsertAt, 0), first.Render(first.Insertion, first.Name, name)),
        };
        for (var i = 1; i < p.Places.Length; i++)
        {
            if (p.Places[i].Uri != p.Places[0].Uri)
            {
                continue;
            }

            var span = Positions.ToSpan(text, p.Places[i].Range);
            if (await OfAsync(document, text, span, p.Options, cancellationToken).ConfigureAwait(false) is not { } other)
            {
                places[i] = ExtractDuplicateStates.Unsupported;
            }
            else if (SymbolEqualityComparer.Default.Equals(first.Type, other.Type))
            {
                places[i] = Same(first, other, cancellationToken) ? ExtractDuplicateStates.Replaced : ExtractDuplicateStates.Different;
                if (places[i] == ExtractDuplicateStates.Replaced)
                {
                    changes.Add(new TextChange(other.Span, other.Render(other.Call, other.Name, name)));
                }
            }
        }

        var edits = changes.OrderBy(c => c.Span.Start).Select(c => new TextEdit(Positions.ToRange(text, c.Span), c.NewText!)).ToArray();
        var edit = new WorkspaceEdit([new TextDocumentEdit(new OptionalVersionedTextDocumentIdentifier(DocumentUris.FromPath(document.FilePath!), versionOf(document.FilePath!)), edits)]);
        return new ExtractDuplicateResult(edit, name, first.Type.Name, places, p.Name is not null && !first.Type.GetMembers(p.Name).IsEmpty);
    }

    private static async Task<Extracted?> OfAsync(Document document, SourceText text, TextSpan span, FormattingOptions? options, CancellationToken cancellationToken)
    {
        if (ProviderCatalog.Refactorings(document.Project.Language).FirstOrDefault(p => p.GetType().Name == Provider) is not { } provider
            || await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is not { } root
            || await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model)
        {
            return null;
        }

        // The member the place is in: the method goes after it.
        if (root.FindNode(span).AncestorsAndSelf().FirstOrDefault(n => n.Parent is { } parent && model.GetDeclaredSymbol(parent, cancellationToken) is INamedTypeSymbol) is not { } member)
        {
            return null; // top-level statements
        }

        var type = (INamedTypeSymbol)model.GetDeclaredSymbol(member.Parent!, cancellationToken)!;
        var actions = new List<RoslynCodeAction>();
        await provider.ComputeRefactoringsAsync(new CodeRefactoringContext(document, span, actions.Add, cancellationToken)).ConfigureAwait(false);
        if (actions.SelectMany(a => a.NestedActions.IsDefaultOrEmpty ? [a] : a.NestedActions).FirstOrDefault(a => a.Title == "Extract method") is not { } action)
        {
            return null;
        }

        var operations = await action.GetOperationsAsync(cancellationToken).ConfigureAwait(false);
        if (operations.OfType<ApplyChangesOperation>().LastOrDefault()?.ChangedSolution is not { } changed)
        {
            return null;
        }

        changed = await FormattingFeature.FormatChangesAsync(document.Project.Solution, changed, options, cancellationToken).ConfigureAwait(false);
        var after = changed.GetDocument(document.Id)!;
        var newRoot = (await after.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
        var newText = await after.GetTextAsync(cancellationToken).ConfigureAwait(false);
        if (newRoot.GetAnnotatedNodesAndTokens(WarningAnnotation.Kind).Any() || newRoot.GetAnnotatedNodesAndTokens(ConflictAnnotation.Kind).Any()) // it says it may not do the same
        {
            return null;
        }

        // The place became the call, and the method follows its member; everything else is as it was, or this isn't understood.
        if (newRoot.DescendantNodes().FirstOrDefault(n => n.SpanStart == member.SpanStart && n.RawKind == member.RawKind) is not { Parent: { } newParent } newMember
            || newParent.ChildNodes().SkipWhile(n => n != newMember).Skip(1).FirstOrDefault() is not { } method)
        {
            return null;
        }

        var callEnd = newMember.Span.End - (member.Span.End - span.End);
        return callEnd >= span.Start
            && Same(text, 0, newText, 0, span.Start)
            && Same(text, span.End, newText, callEnd, member.Span.End - span.End)
            && text.Length - member.Span.End == newText.Length - method.Span.End
            && Same(text, member.Span.End, newText, method.Span.End, text.Length - member.Span.End)
            && await after.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is { } newModel
            && !BreaksCode(model, member.Span, newModel, TextSpan.FromBounds(newMember.SpanStart, method.Span.End), cancellationToken)
            ? new Extracted(method, newModel, span, member.Span.End, TextSpan.FromBounds(span.Start, callEnd), TextSpan.FromBounds(newMember.Span.End, method.Span.End), newText, type)
            : null;
    }

    /// <summary>
    /// Whether the member and its new method have errors that the member didn't: Roslyn extracts a <c>yield</c> into a method
    /// that returns nothing, for one, without a warning of its own.
    /// </summary>
    private static bool BreaksCode(SemanticModel before, TextSpan member, SemanticModel after, TextSpan changed, CancellationToken cancellationToken)
    {
        static Dictionary<string, int> Errors(SemanticModel model, TextSpan span, CancellationToken cancellationToken) =>
            model.GetDiagnostics(span, cancellationToken).Where(d => d.DefaultSeverity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).GroupBy(d => d.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var had = Errors(before, member, cancellationToken);
        return Errors(after, changed, cancellationToken).Any(e => e.Value > had.GetValueOrDefault(e.Key));
    }

    private static bool Same(SourceText a, int startA, SourceText b, int startB, int length) =>
        startB >= 0 && startB + length <= b.Length && a.ToString(new TextSpan(startA, length)) == b.ToString(new TextSpan(startB, length));

    /// <summary>Whether two extracted methods are one: the same tokens, but for the names of what is declared in them, renamed one for one.</summary>
    private static bool Same(Extracted a, Extracted b, CancellationToken cancellationToken)
    {
        var tokensA = a.Method.DescendantTokens().ToList();
        var tokensB = b.Method.DescendantTokens().ToList();
        if (tokensA.Count != tokensB.Count)
        {
            return false;
        }

        var names = a.Method.Language == LanguageNames.VisualBasic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var (forward, back) = (new Dictionary<string, string>(names), new Dictionary<string, string>(names));
        for (var i = 0; i < tokensA.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (tokenA, tokenB) = (tokensA[i], tokensB[i]);
            if (tokenA.RawKind != tokenB.RawKind)
            {
                return false;
            }

            var local = IsLocal(a.Model, tokenA, cancellationToken);
            if (local != IsLocal(b.Model, tokenB, cancellationToken))
            {
                return false;
            }

            if (local)
            {
                if ((forward.TryGetValue(tokenA.ValueText, out var to) && !names.Equals(to, tokenB.ValueText)) || (back.TryGetValue(tokenB.ValueText, out var from) && !names.Equals(from, tokenA.ValueText)))
                {
                    return false;
                }

                forward[tokenA.ValueText] = tokenB.ValueText;
                back[tokenB.ValueText] = tokenA.ValueText;
            }
            else if (!names.Equals(tokenA.Text, tokenB.Text) && !(tokenA.ValueText == a.Name && tokenB.ValueText == b.Name))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a token names a variable, a parameter, a label or a local function: something of the method's own.</summary>
    private static bool IsLocal(SemanticModel model, SyntaxToken token, CancellationToken cancellationToken) =>
        token.Parent is { } parent && token.ValueText.Length > 0 && (char.IsLetter(token.ValueText[0]) || token.ValueText[0] is '_' or '@')
        && (model.GetDeclaredSymbol(parent, cancellationToken) ?? model.GetSymbolInfo(parent, cancellationToken).Symbol) is { } symbol && symbol.Name == token.ValueText
        && symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ILabelSymbol or IMethodSymbol { MethodKind: MethodKind.LocalFunction };
}
