using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// The tests that <see cref="TestCandidatesFeature"/> can't see in a file's syntax, from its loaded project (ADR 0010):
/// methods whose attribute derives from a framework's under a name of its own, and tests a class inherits. Everything
/// comes from declarations, so no method body is bound.
/// </summary>
internal sealed class TestSymbols(SemanticModel model, string uri, CancellationToken cancellationToken)
{
    private enum Framework
    {
        /// <summary>A test attribute known by its name only: its package isn't restored.</summary>
        Unresolved,
        Xunit,
        NUnit,
        MSTest,
        TUnit,
    }

    private readonly record struct TestKind(Framework Framework, bool Parameterized);

    /// <summary>
    /// The source files other than the scanned one that its tests come from (its classes' bases, its attributes' classes),
    /// as URIs: a change to one can change this file's tests.
    /// </summary>
    public HashSet<string> DependsOn { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether an attribute the scan doesn't know by name can be a test's: not the ones the frameworks and .NET have for
    /// other jobs, which most test files use. A project whose files have nothing to ask about is never compiled for it.
    /// </summary>
    public static bool IsUnknown(string attribute) => !s_knownNotTests.Contains(attribute) && !TestCandidatesFeature.s_parameterizedAttributes.Contains(attribute);

    private static readonly HashSet<string> s_knownNotTests = new(StringComparer.Ordinal)
    {
        "SetUp", "TearDown", "OneTimeSetUp", "OneTimeTearDown", "TestInitialize", "TestCleanup", "ClassInitialize", "ClassCleanup",
        "AssemblyInitialize", "AssemblyCleanup", "GlobalTestInitialize", "GlobalTestCleanup", "Before", "After", "BeforeEvery", "AfterEvery",
        "Trait", "Category", "TestCategory", "Description", "Ignore", "Explicit", "Order", "Timeout", "Retry", "Repeat", "Property", "Owner", "Priority",
        "Obsolete", "Conditional", "MethodImpl", "DllImport", "LibraryImport", "GeneratedRegex", "SuppressMessage", "UnconditionalSuppressMessage",
        "DebuggerStepThrough", "DebuggerHidden", "ExcludeFromCodeCoverage", "ModuleInitializer", "SupportedOSPlatform", "UnsupportedOSPlatform",
    };

    /// <summary>Whether <paramref name="declaration"/>, a method of the file, is a test by what its attributes derive from.</summary>
    public bool IsTest(SyntaxNode declaration, out bool parameterized)
    {
        var kind = model.GetDeclaredSymbol(declaration, cancellationToken) is IMethodSymbol method ? KindOf(method, trackSource: true) : null;
        parameterized = kind is { Parameterized: true };
        return kind is not null;
    }

    /// <summary>
    /// The tests the class declared by <paramref name="declaration"/> inherits, as its own (the runners report them so),
    /// each located where it's declared.
    /// </summary>
    /// <param name="typeName">The class's managed name.</param>
    /// <param name="ns">Its namespace.</param>
    /// <param name="own">The names of the tests already found in the class.</param>
    /// <param name="classRange">Where the class is: a test inherited from an assembly has no place of its own.</param>
    /// <param name="rangeOf">A method declaration's range, without its attributes.</param>
    public IEnumerable<TestCandidate> Inherited(SyntaxNode declaration, string typeName, string? ns, IEnumerable<string> own, Protocol.Range classRange, Func<SyntaxNode, TextSpan> rangeOf)
    {
        if (model.GetDeclaredSymbol(declaration, cancellationToken) is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false, IsStatic: false } type || IsGeneric(type))
        {
            yield break; // the runners can't make a generic class either
        }

        var found = own.ToHashSet(StringComparer.Ordinal);
        var overridden = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        for (var level = type; level is { SpecialType: SpecialType.None }; level = level.BaseType)
        {
            var inherited = !SymbolEqualityComparer.Default.Equals(level, type);
            if (inherited)
            {
                Track(level);
            }

            foreach (var method in level.GetMembers().OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.Ordinary))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var hidden = overridden.Contains(method.OriginalDefinition);
                if (method.OverriddenMethod is { } next)
                {
                    overridden.Add(next.OriginalDefinition);
                }

                if (hidden || method.IsAbstract || method.IsStatic || method.DeclaredAccessibility != Accessibility.Public || found.Contains(method.Name)
                    || KindOf(method, trackSource: false) is not { } kind || !Inherits(type, kind.Framework))
                {
                    continue;
                }

                found.Add(method.Name);
                var (file, range) = Locate(method, rangeOf);
                yield return new TestCandidate(TestCandidateKinds.Method, method.Name, typeName, ns, range?.Declaration ?? classRange, range?.Name ?? classRange,
                    kind.Parameterized || method.Parameters.Length > 0)
                {
                    Uri = file == uri ? null : file,
                };
            }
        }
    }

    /// <summary>MSTest and TUnit take a class's inherited tests only when the class itself says so; xUnit and NUnit always do.</summary>
    private static bool Inherits(INamedTypeSymbol type, Framework framework) => framework switch
    {
        Framework.MSTest => type.GetAttributes().Any(a => Derives(a.AttributeClass, "Microsoft.VisualStudio.TestTools.UnitTesting.TestClassAttribute")),
        Framework.TUnit => type.GetAttributes().Any(a => Derives(a.AttributeClass, "TUnit.Core.InheritsTestsAttribute")),
        _ => true,
    };

    private static bool IsGeneric(INamedTypeSymbol type)
    {
        for (var outer = type; outer is not null; outer = outer.ContainingType)
        {
            if (outer.Arity > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>What test <paramref name="method"/> is, by its own attributes or, where the framework inherits them, those of a method it overrides.</summary>
    private TestKind? KindOf(IMethodSymbol method, bool trackSource)
    {
        for (var declared = method; declared is not null; declared = declared.OverriddenMethod)
        {
            foreach (var attribute in declared.GetAttributes())
            {
                if (trackSource && attribute.AttributeClass is { } type)
                {
                    Track(type);
                }

                if (KindOf(attribute.AttributeClass) is { } kind && (SymbolEqualityComparer.Default.Equals(declared, method) || kind.Framework is Framework.Xunit or Framework.NUnit))
                {
                    return kind;
                }
            }
        }

        return null;
    }

    private static TestKind? KindOf(INamedTypeSymbol? attribute)
    {
        if (attribute is null)
        {
            return null;
        }

        if (attribute.TypeKind == TypeKind.Error)
        {
            var name = attribute.Name.EndsWith("Attribute", StringComparison.Ordinal) ? attribute.Name[..^"Attribute".Length] : attribute.Name;
            return TestCandidatesFeature.TestAttributeOf([name]) is { } known ? new TestKind(Framework.Unresolved, TestCandidatesFeature.s_parameterizedAttributes.Contains(known)) : null;
        }

        // NUnit's and xUnit v3's test attributes are what implements their interfaces.
        foreach (var contract in attribute.AllInterfaces)
        {
            switch (contract.ToDisplayString())
            {
                case "Xunit.v3.IFactAttribute":
                    return new TestKind(Framework.Xunit, attribute.AllInterfaces.Any(i => i.ToDisplayString() == "Xunit.v3.ITheoryAttribute"));
                case "NUnit.Framework.Interfaces.ITestBuilder":
                    return new TestKind(Framework.NUnit, Parameterized: true);
                case "NUnit.Framework.Interfaces.ISimpleTestBuilder" when !attribute.AllInterfaces.Any(i => i.ToDisplayString() == "NUnit.Framework.Interfaces.ITestBuilder"):
                    return new TestKind(Framework.NUnit, Parameterized: false);
            }
        }

        return Derives(attribute, "Xunit.FactAttribute") ? new TestKind(Framework.Xunit, Derives(attribute, "Xunit.TheoryAttribute"))
            : Derives(attribute, "Microsoft.VisualStudio.TestTools.UnitTesting.TestMethodAttribute")
                ? new TestKind(Framework.MSTest, Derives(attribute, "Microsoft.VisualStudio.TestTools.UnitTesting.DataTestMethodAttribute"))
            : Derives(attribute, "TUnit.Core.BaseTestAttribute") ? new TestKind(Framework.TUnit, Parameterized: false)
            : null;
    }

    private static bool Derives(INamedTypeSymbol? type, string name)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (type.ToDisplayString() == name)
            {
                return true;
            }
        }

        return false;
    }

    private void Track(INamedTypeSymbol type)
    {
        for (var level = type; level is { SpecialType: SpecialType.None }; level = level.BaseType)
        {
            foreach (var reference in level.DeclaringSyntaxReferences)
            {
                if (reference.SyntaxTree.FilePath is { Length: > 0 } path && DocumentUris.FromPath(path) is var file && file != uri)
                {
                    DependsOn.Add(file);
                }
            }
        }
    }

    private (string? File, (Protocol.Range Declaration, Protocol.Range Name)? Range) Locate(IMethodSymbol method, Func<SyntaxNode, TextSpan> rangeOf)
    {
        if (method.DeclaringSyntaxReferences.FirstOrDefault() is not { SyntaxTree.FilePath.Length: > 0 } reference
            || method.Locations.FirstOrDefault(l => l.SourceTree == reference.SyntaxTree) is not { } name)
        {
            return (null, null);
        }

        var text = reference.SyntaxTree.GetText(cancellationToken);
        return (DocumentUris.FromPath(reference.SyntaxTree.FilePath),
            (Positions.ToRange(text, rangeOf(reference.GetSyntax(cancellationToken))), Positions.ToRange(text, name.SourceSpan)));
    }
}
