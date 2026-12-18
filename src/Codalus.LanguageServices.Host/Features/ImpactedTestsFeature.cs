using System.Diagnostics;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// Continuous testing's impact analysis (M74a, ADR 0138): the test methods a saved edit reaches. The members whose
/// declarations the changed lines touch are followed up the call graph: every member that references one (a call, a
/// property's or field's use, a type's mention), the base members an override overrides and the interface members it
/// implements (code calling those may reach it), and a type's members when the type itself changed. A test method
/// reached is an answer; a member of a test class that no code references (its constructor, a field, a set-up method)
/// stands for its class's tests. What can't be bounded says so instead: a change outside any type, a document that
/// isn't C#, or more than <see cref="MaxSymbols"/> members or <see cref="MaxTime"/> of searching.
/// </summary>
internal static class ImpactedTestsFeature
{
    /// <summary>The most members the search follows before it gives up as unbounded.</summary>
    internal const int MaxSymbols = 3000;

    internal static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(20);

    /// <summary>The attributes that mark a test method (and their subclasses: <c>AvaloniaFact</c>, a custom <c>Fact</c>).</summary>
    private static readonly HashSet<string> s_testAttributes = new(StringComparer.Ordinal)
    {
        "FactAttribute", "TheoryAttribute", // xUnit
        "TestAttribute", "TestCaseAttribute", "TestCaseSourceAttribute", "TheoryAttribute", // NUnit
        "TestMethodAttribute", "DataTestMethodAttribute", // MSTest
    };

    public static async Task<ImpactedTestsResult> FindAsync(Solution solution, ImpactedTestsParams request, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var start = new List<ISymbol>();
        foreach (var change in request.Changes)
        {
            if (await WorkspaceManager.FindDocumentAsync(solution, change.Uri, cancellationToken).ConfigureAwait(false) is not { } document)
            {
                return Unbounded("isn't in the solution's C# projects", change.Uri);
            }

            if (document.Project.Language != LanguageNames.CSharp)
            {
                return Unbounded("isn't C#", change.Uri);
            }

            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
            if (root is null || model is null)
            {
                return Unbounded("couldn't be read", change.Uri);
            }

            foreach (var range in change.Ranges)
            {
                var span = LineSpan(text, range);
                var members = ChangedMembers(root, model, span, cancellationToken);
                if (members.Count == 0)
                {
                    // Not in a member: the type it's in (its attributes, base list, a primary constructor), or nothing.
                    if (TypeAt(root, model, span, cancellationToken) is not { } type)
                    {
                        if (span.Length == 0 || root.DescendantTokens(span).All(t => t.IsKind(SyntaxKind.EndOfFileToken)))
                        {
                            continue; // a blank line, or the end of the file
                        }

                        return Unbounded($"changes lines {range.Start.Line + 1}–{range.End.Line + 1} outside a type (its usings or namespace)", change.Uri);
                    }

                    members.Add(type);
                }

                start.AddRange(members);
            }
        }

        var tests = new Dictionary<ISymbol, ImpactedTest>(SymbolEqualityComparer.Default);
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var queue = new Queue<ISymbol>();
        void Enqueue(ISymbol symbol)
        {
            symbol = Normalize(symbol);
            if (seen.Add(symbol))
            {
                queue.Enqueue(symbol);
            }
        }

        foreach (var symbol in start)
        {
            Enqueue(symbol);
        }

        while (queue.TryDequeue(out var symbol))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (seen.Count > MaxSymbols || watch.Elapsed > MaxTime)
            {
                return new ImpactedTestsResult([], true, $"the edit reaches more than {MaxSymbols:N0} members, or took more than {MaxTime.TotalSeconds:0} s to follow", seen.Count);
            }

            if (symbol is IMethodSymbol method && IsTest(method))
            {
                if (Test(method) is { } test)
                {
                    tests[method] = test;
                }

                continue;
            }

            if (symbol is INamedTypeSymbol type)
            {
                // A type's change reaches every member of it (a base type's, every derived one's: they inherit it).
                foreach (var member in type.GetMembers().Where(m => !m.IsImplicitlyDeclared || m is IMethodSymbol { MethodKind: MethodKind.Constructor }))
                {
                    Enqueue(member);
                }
            }

            // Code that calls an overridden or implemented member may reach this one.
            if (symbol is IMethodSymbol or IPropertySymbol or IEventSymbol)
            {
                for (var overridden = Overridden(symbol); overridden is not null; overridden = Overridden(overridden))
                {
                    Enqueue(overridden);
                }

                foreach (var implemented in await SymbolFinder.FindImplementedInterfaceMembersAsync(symbol, solution, cancellationToken: cancellationToken).ConfigureAwait(false))
                {
                    Enqueue(implemented);
                }
            }

            var referenced = false;
            foreach (var reference in await SymbolFinder.FindReferencesAsync(symbol, solution, cancellationToken).ConfigureAwait(false))
            {
                foreach (var location in reference.Locations)
                {
                    if (location.IsImplicit || location.Document.Project.Language != LanguageNames.CSharp)
                    {
                        continue;
                    }

                    if (await EnclosingMemberAsync(location, cancellationToken).ConfigureAwait(false) is { } user && !SymbolEqualityComparer.Default.Equals(user, symbol))
                    {
                        referenced = true;
                        Enqueue(user);
                    }
                }
            }

            // A member of a test class no code reaches (its constructor, a field, a set-up method): its class's tests.
            if (!referenced && symbol.ContainingType is { } owner && HasTests(owner))
            {
                foreach (var test in TestsOf(owner))
                {
                    Enqueue(test);
                }
            }
        }

        return new ImpactedTestsResult([.. tests.Values.OrderBy(t => t.Name, StringComparer.Ordinal)], false, null, seen.Count);
    }

    private static ImpactedTestsResult Unbounded(string why, string uri) =>
        new([], true, $"{(DocumentUris.ToPath(uri) is { } path ? Path.GetFileName(path) : uri)} {why}", 0);

    private static TextSpan LineSpan(SourceText text, Protocol.Range range)
    {
        var first = Math.Clamp(range.Start.Line, 0, Math.Max(0, text.Lines.Count - 1));
        var last = Math.Clamp(range.End.Line, first, Math.Max(0, text.Lines.Count - 1));
        return text.Lines.Count == 0 ? default : TextSpan.FromBounds(text.Lines[first].Start, text.Lines[last].End);
    }

    /// <summary>The members whose declarations <paramref name="span"/> touches, the innermost (a local function's member).</summary>
    internal static List<ISymbol> ChangedMembers(SyntaxNode root, SemanticModel model, TextSpan span, CancellationToken cancellationToken)
    {
        var members = new List<ISymbol>();
        foreach (var node in root.DescendantNodes(span))
        {
            if (!node.FullSpan.IntersectsWith(span) && !(span.Length == 0 && node.FullSpan.Contains(span.Start)))
            {
                continue;
            }

            switch (node)
            {
                case BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or EnumMemberDeclarationSyntax or DelegateDeclarationSyntax:
                    if (model.GetDeclaredSymbol(node, cancellationToken) is { } member)
                    {
                        members.Add(member);
                    }

                    break;
                case BaseFieldDeclarationSyntax field:
                    members.AddRange(field.Declaration.Variables.Select(v => model.GetDeclaredSymbol(v, cancellationToken)).OfType<ISymbol>());
                    break;
                case GlobalStatementSyntax global when model.GetEnclosingSymbol(global.SpanStart, cancellationToken) is { ContainingType: { } program }:
                    // A top-level program: tests reach it through its Program type (WebApplicationFactory<Program>).
                    members.Add(program);
                    break;
            }
        }

        return members;
    }

    private static INamedTypeSymbol? TypeAt(SyntaxNode root, SemanticModel model, TextSpan span, CancellationToken cancellationToken)
    {
        var node = root.FindNode(span.Length == 0 ? new TextSpan(Math.Min(span.Start, Math.Max(0, root.FullSpan.End - 1)), 0) : span, getInnermostNodeForTie: true);
        return node.AncestorsAndSelf().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault() is { } declaration
            ? model.GetDeclaredSymbol(declaration, cancellationToken)
            : null;
    }

    /// <summary>The member (method, property, field, event) or type a reference is in, never a local function or lambda.</summary>
    private static async Task<ISymbol?> EnclosingMemberAsync(ReferenceLocation location, CancellationToken cancellationToken)
    {
        if (await location.Document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model)
        {
            return null;
        }

        var symbol = model.GetEnclosingSymbol(location.Location.SourceSpan.Start, cancellationToken);
        while (symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction, ContainingSymbol: { } outer })
        {
            symbol = outer;
        }

        // A field initializer's enclosing symbol is the field; an attribute's or a base list's is the type; a using's, the namespace.
        return symbol is INamespaceSymbol ? null : symbol;
    }

    private static ISymbol Normalize(ISymbol symbol) => symbol switch
    {
        IMethodSymbol { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet, AssociatedSymbol: { } property } => property.OriginalDefinition,
        IMethodSymbol { MethodKind: MethodKind.EventAdd or MethodKind.EventRemove, AssociatedSymbol: { } @event } => @event.OriginalDefinition,
        IMethodSymbol { ReducedFrom: { } reduced } => reduced.OriginalDefinition,
        _ => symbol.OriginalDefinition,
    };

    private static ISymbol? Overridden(ISymbol symbol) => symbol switch
    {
        IMethodSymbol method => method.OverriddenMethod,
        IPropertySymbol property => property.OverriddenProperty,
        IEventSymbol @event => @event.OverriddenEvent,
        _ => null,
    };

    internal static bool IsTest(IMethodSymbol method) =>
        method.GetAttributes().Any(a => a.AttributeClass is { } attribute && Lineage(attribute).Any(t => s_testAttributes.Contains(t.Name)));

    private static IEnumerable<INamedTypeSymbol> Lineage(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }

    private static bool HasTests(INamedTypeSymbol type) => TestsOf(type).Any();

    /// <summary>The test methods of a class, its base classes' included (a derived class runs them).</summary>
    private static IEnumerable<IMethodSymbol> TestsOf(INamedTypeSymbol type) =>
        Lineage(type).SelectMany(t => t.GetMembers()).OfType<IMethodSymbol>().Where(IsTest);

    private static ImpactedTest? Test(IMethodSymbol method)
    {
        if (method.Locations.FirstOrDefault(l => l.IsInSource) is not { SourceTree.FilePath: { Length: > 0 } file } location)
        {
            return null;
        }

        var type = method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted).WithGenericsOptions(SymbolDisplayGenericsOptions.None));
        return new ImpactedTest(DocumentUris.FromPath(file), Positions.ToRange(location.GetLineSpan().Span), type + "." + method.Name);
    }
}
