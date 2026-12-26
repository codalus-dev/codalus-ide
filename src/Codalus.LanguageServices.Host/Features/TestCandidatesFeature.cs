using System.Text;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// <c>codalus/testCandidates</c> (ADR 0010): test methods and classes by attribute name, from syntax only. Attribute
/// names are matched without their namespace and <c>Attribute</c> suffix, so custom attributes that follow the usual
/// naming (<c>SkippableFact</c>, <c>AvaloniaTheory</c>, <c>UITestMethod</c>) are found too. Once the solution has
/// loaded, <see cref="TestSymbols"/> adds what syntax doesn't say: inherited tests, and attributes with other names.
/// </summary>
internal static class TestCandidatesFeature
{
    // xUnit (Fact, Theory and their *Fact/*Theory variants), NUnit, MSTest (and *TestMethod), TUnit.
    internal static readonly HashSet<string> s_methodAttributes = new(StringComparer.Ordinal)
    {
        "Test", "TestCase", "TestCaseSource", "Theory", "Fact", "TestMethod", "DataTestMethod",
    };

    internal static readonly HashSet<string> s_parameterizedAttributes = new(StringComparer.Ordinal)
    {
        "Theory", "TestCase", "TestCaseSource", "DataTestMethod", "DataRow", "DynamicData", "InlineData", "MemberData", "ClassData",
        "Arguments", "MethodDataSource", "ClassDataSource", "Values", "Range", "Random", "ValueSource",
    };

    internal static readonly HashSet<string> s_classAttributes = new(StringComparer.Ordinal) { "TestFixture", "TestClass" };

    public static async Task<TestCandidatesResult> FindAsync(Solution solution, IReadOnlyList<TextDocumentIdentifier> documents, bool loading, CancellationToken cancellationToken)
    {
        var results = new DocumentTestCandidates[documents.Count];
        await Parallel.ForAsync(0, documents.Count, cancellationToken, async (i, ct) =>
        {
            var uri = documents[i].Uri;
            results[i] = await FindInDocumentAsync(solution, uri, loading, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return new TestCandidatesResult(results);
    }

    private static async Task<DocumentTestCandidates> FindInDocumentAsync(Solution solution, string uri, bool loading, CancellationToken cancellationToken)
    {
        if (await SyntaxTrees.GetAsync(solution, uri, cancellationToken).ConfigureAwait(false) is not { } tree)
        {
            return new DocumentTestCandidates(uri, []);
        }

        var root = await tree.GetRootAsync(cancellationToken).ConfigureAwait(false);
        var sourceText = await tree.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var isVisualBasic = root.Language == LanguageNames.VisualBasic;

        // While the solution loads, what a project refers to may be missing: syntax only, and the shell asks again after.
        TestSymbols? symbols = null;
        if (!loading && (isVisualBasic ? VisualBasicTestCandidates.NeedsSymbols(root) : NeedsSymbols(root))
            && await WorkspaceManager.FindDocumentAsync(solution, uri, cancellationToken).ConfigureAwait(false) is { } document
            && !WorkspaceManager.IsMiscellaneous(document.Project)
            && await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is { } model)
        {
            symbols = new TestSymbols(model, uri, cancellationToken);
        }

        TestCandidate[] candidates;
        if (isVisualBasic)
        {
            // Visual Basic (M35): every type is in the project's root namespace too.
            var rootNamespace = DocumentUris.ToPath(uri) is { } path && solution.GetDocumentIdsWithFilePath(path).FirstOrDefault() is { } id
                && solution.GetProject(id.ProjectId)?.CompilationOptions is { } options
                ? VisualBasicTestCandidates.RootNamespace(options)
                : null;
            candidates = VisualBasicTestCandidates.Find(root, sourceText, rootNamespace, symbols);
        }
        else
        {
            candidates = Find(root, sourceText, symbols);
        }

        return new DocumentTestCandidates(uri, candidates) { DependsOn = symbols is { DependsOn.Count: > 0 } ? [.. symbols.DependsOn] : null };
    }

    /// <summary>
    /// Whether the file has a class with a base class, or a method with an attribute that isn't known by name: only those
    /// can have tests its syntax doesn't show, and asking compiles the project.
    /// </summary>
    internal static bool NeedsSymbols(SyntaxNode root) =>
        root.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax).OfType<TypeDeclarationSyntax>()
            .Any(type => type is ClassDeclarationSyntax or RecordDeclarationSyntax
                && (type.BaseList is { Types: [var first, ..] } && !IsInterfaceName(first.Type)
                    || type.Members.OfType<MethodDeclarationSyntax>().Any(m => TestAttribute(m.AttributeLists) is null
                        && m.AttributeLists.SelectMany(l => l.Attributes).Any(a => TestSymbols.IsUnknown(SimpleName(a.Name))))));

    /// <summary><c>IDisposable</c>, <c>Xunit.IClassFixture&lt;T&gt;</c>: a base list that starts with one has no base class.</summary>
    private static bool IsInterfaceName(TypeSyntax type) =>
        type is NameSyntax name && SimpleName(name) is ['I', var second, ..] && char.IsUpper(second);

    /// <summary>The name of a test attribute among <paramref name="names"/> (simple names without <c>Attribute</c>), as <see cref="TestAttribute"/> reads them.</summary>
    internal static string? TestAttributeOf(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            if (s_methodAttributes.Contains(name))
            {
                return name;
            }

            foreach (var suffix in new[] { "Fact", "Theory", "TestMethod" })
            {
                if (name.EndsWith(suffix, StringComparison.Ordinal))
                {
                    return suffix;
                }
            }
        }

        return null;
    }

    /// <summary>The candidates in a parsed file, in document order.</summary>
    internal static TestCandidate[] Find(SyntaxNode root, SourceText text, TestSymbols? symbols = null)
    {
        var results = new List<TestCandidate>();
        foreach (var type in root.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax).OfType<TypeDeclarationSyntax>())
        {
            if (type is not (ClassDeclarationSyntax or RecordDeclarationSyntax or StructDeclarationSyntax)
                || type.Modifiers.Any(SyntaxKind.AbstractKeyword) || type.Modifiers.Any(SyntaxKind.StaticKeyword) && !HasAttribute(type.AttributeLists, s_classAttributes))
            {
                continue;
            }

            var ns = Namespace(type);
            var typeName = (ns is null ? string.Empty : ns + ".") + NestedName(type);
            var methods = new List<TestCandidate>();
            foreach (var method in type.Members.OfType<MethodDeclarationSyntax>())
            {
                var attribute = TestAttribute(method.AttributeLists);
                var byType = false;
                if (attribute is null && (method.AttributeLists.Count == 0 || symbols is null || !symbols.IsTest(method, out byType)))
                {
                    continue;
                }

                var parameterized = byType || method.ParameterList.Parameters.Count > 0 || attribute is not null && s_parameterizedAttributes.Contains(attribute)
                    || method.AttributeLists.SelectMany(l => l.Attributes).Any(a => s_parameterizedAttributes.Contains(SimpleName(a.Name)));
                methods.Add(new TestCandidate(
                    TestCandidateKinds.Method,
                    method.Identifier.ValueText,
                    typeName,
                    ns,
                    Positions.ToRange(text, WithoutAttributes(method)),
                    Positions.ToRange(text, method.Identifier.Span),
                    parameterized));
            }

            if (symbols is not null && type.BaseList is not null)
            {
                methods.AddRange(symbols.Inherited(type, typeName, ns, methods.Select(m => m.Name), Positions.ToRange(text, WithoutAttributes(type)),
                    n => n is MemberDeclarationSyntax member ? WithoutAttributes(member) : n.Span));
            }

            if (methods.Count > 0 || HasAttribute(type.AttributeLists, s_classAttributes))
            {
                results.Add(new TestCandidate(
                    TestCandidateKinds.Class,
                    type.Identifier.ValueText,
                    typeName,
                    ns,
                    Positions.ToRange(text, WithoutAttributes(type)),
                    Positions.ToRange(text, type.Identifier.Span),
                    Parameterized: false));
                results.AddRange(methods);
            }
        }

        return [.. results];
    }

    /// <summary>The declaration from its modifiers (or keyword) on: editor glyphs go on the declaration's line, not an attribute's.</summary>
    private static TextSpan WithoutAttributes(MemberDeclarationSyntax member)
    {
        var start = member.AttributeLists.Count > 0
            ? member.AttributeLists[^1].GetLastToken().GetNextToken().SpanStart
            : member.SpanStart;
        return TextSpan.FromBounds(Math.Min(start, member.Span.End), member.Span.End);
    }

    private static string? TestAttribute(SyntaxList<AttributeListSyntax> lists)
    {
        foreach (var attribute in lists.SelectMany(l => l.Attributes))
        {
            var name = SimpleName(attribute.Name);
            if (s_methodAttributes.Contains(name))
            {
                return name;
            }

            if (name.EndsWith("Fact", StringComparison.Ordinal))
            {
                return "Fact";
            }

            if (name.EndsWith("Theory", StringComparison.Ordinal))
            {
                return "Theory";
            }

            if (name.EndsWith("TestMethod", StringComparison.Ordinal))
            {
                return "TestMethod";
            }
        }

        return null;
    }

    private static bool HasAttribute(SyntaxList<AttributeListSyntax> lists, HashSet<string> names) =>
        lists.SelectMany(l => l.Attributes).Any(a => names.Contains(SimpleName(a.Name)));

    /// <summary><c>Xunit.FactAttribute</c> → <c>Fact</c>.</summary>
    private static string SimpleName(NameSyntax name)
    {
        var simple = name switch
        {
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,
            SimpleNameSyntax s => s.Identifier.ValueText,
            _ => name.ToString(),
        };
        return simple.EndsWith("Attribute", StringComparison.Ordinal) && simple.Length > "Attribute".Length ? simple[..^"Attribute".Length] : simple;
    }

    private static string? Namespace(SyntaxNode node)
    {
        var parts = new List<string>();
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is BaseNamespaceDeclarationSyntax ns)
            {
                parts.Insert(0, ns.Name.ToString().Replace(" ", string.Empty, StringComparison.Ordinal));
            }
        }

        return parts.Count == 0 ? null : string.Join('.', parts);
    }

    /// <summary><c>Outer+Inner`1</c>: the metadata name within the namespace, as runners report it.</summary>
    private static string NestedName(TypeDeclarationSyntax type)
    {
        var builder = new StringBuilder();
        for (SyntaxNode? node = type; node is TypeDeclarationSyntax declaration; node = node.Parent)
        {
            var name = declaration.Identifier.ValueText;
            if (declaration.TypeParameterList is { Parameters.Count: > 0 } parameters)
            {
                name += "`" + parameters.Parameters.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            builder.Insert(0, builder.Length == 0 ? name : name + "+");
        }

        return builder.ToString();
    }
}
