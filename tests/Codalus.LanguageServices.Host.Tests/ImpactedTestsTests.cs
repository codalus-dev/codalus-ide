using Codalus.LanguageServices.Host.Features;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// Continuous testing's impact analysis (M74a, ADR 0138) on a library and its tests, with golden answers: an edited
/// method, property, override, interface implementation, generic method, a member used only through a lambda, a test
/// class's set-up, a type's base list, and what it can't bound.
/// </summary>
public sealed class ImpactedTestsTests
{
    private const string Library = """
        using System;
        using System.Collections.Generic;
        using System.Linq;

        namespace App.Core;

        public interface IPricing
        {
            decimal Price(int quantity);
        }

        public class StandardPricing : IPricing
        {
            public decimal Price(int quantity) => quantity * UnitPrice;

            public decimal UnitPrice { get; set; } = 2m;
        }

        public abstract class Shape
        {
            public abstract double Area();

            public string Describe() => GetType().Name + " " + Area();
        }

        public sealed class Square(double side) : Shape
        {
            public override double Area() => side * side;
        }

        public sealed class Circle(double radius) : Shape
        {
            public override double Area() => Math.PI * radius * radius;
        }

        public static class Sequences
        {
            public static T Largest<T>(IEnumerable<T> items) where T : IComparable<T> => items.Max()!;

            public static int Twice(int value) => value * 2;

            public static int[] Doubled(int[] values) => values.Select(v => Twice(v)).ToArray();
        }

        public sealed class Cart(IPricing pricing)
        {
            public decimal Total(int quantity) => pricing.Price(quantity);
        }

        public sealed class Unused
        {
            public int Nothing() => 0;
        }
        """;

    private const string Tests = """
        using App.Core;
        using Xunit;

        namespace App.Tests;

        public sealed class PricingTests
        {
            [Fact]
            public void Cart_totals_through_the_interface() => Assert.Equal(4m, new Cart(new StandardPricing()).Total(2));

            [Fact]
            public void Unit_price_is_two() => Assert.Equal(2m, new StandardPricing().UnitPrice);
        }

        public sealed class ShapeTests
        {
            [Fact]
            public void Square_area() => Assert.Equal(4, new Square(2).Area());

            [Fact]
            public void Circle_described() => Assert.StartsWith("Circle", new Circle(1).Describe());
        }

        public sealed class SequenceTests
        {
            private readonly int[] _values;

            public SequenceTests() => _values = Sequences.Doubled([1, 2]);

            [Fact]
            public void Largest_of_strings() => Assert.Equal("b", Sequences.Largest(new[] { "a", "b" }));

            [Fact]
            public void Doubled_values() => Assert.Equal(4, _values[1]);

            [Theory]
            [InlineData(1)]
            public void Always_true(int value) => Assert.True(value > 0);
        }

        public sealed class Helpers
        {
            public static Cart NewCart() => new(new StandardPricing());
        }
        """;

    private const string Xunit = """
        namespace Xunit;

        [System.AttributeUsage(System.AttributeTargets.Method)]
        public class FactAttribute : System.Attribute;

        public class TheoryAttribute : FactAttribute;

        [System.AttributeUsage(System.AttributeTargets.Method, AllowMultiple = true)]
        public sealed class InlineDataAttribute(params object[] data) : System.Attribute;

        public static class Assert
        {
            public static void Equal<T>(T expected, T actual) { }

            public static void StartsWith(string expected, string actual) { }

            public static void True(bool condition) { }
        }
        """;

    private static readonly string s_folder = Path.Combine(Path.GetTempPath(), "codalus-impact");
    private static readonly string s_library = Path.Combine(s_folder, "App.Core", "Library.cs");
    private static readonly string s_tests = Path.Combine(s_folder, "App.Tests", "Tests.cs");

    private static Solution Solution(AdhocWorkspace workspace, string library = Library)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is "System.Private.CoreLib.dll" or "System.Runtime.dll" or "System.Linq.dll" or "System.Collections.dll" or "netstandard.dll")
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        var core = ProjectId.CreateNewId();
        var tests = ProjectId.CreateNewId();
        return workspace.CurrentSolution
            .AddProject(ProjectInfo.Create(core, VersionStamp.Default, "App.Core", "App.Core", LanguageNames.CSharp, metadataReferences: references,
                compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)))
            .AddDocument(DocumentId.CreateNewId(core), "Library.cs", SourceText.From(library), filePath: s_library)
            .AddProject(ProjectInfo.Create(tests, VersionStamp.Default, "App.Tests", "App.Tests", LanguageNames.CSharp, metadataReferences: references,
                projectReferences: [new ProjectReference(core)],
                compilationOptions: new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)))
            .AddDocument(DocumentId.CreateNewId(tests), "Tests.cs", SourceText.From(Tests), filePath: s_tests)
            .AddDocument(DocumentId.CreateNewId(tests), "Xunit.cs", SourceText.From(Xunit), filePath: Path.Combine(s_folder, "App.Tests", "Xunit.cs"));
    }

    /// <summary>The line (0-based) of the first line of <paramref name="code"/> that contains <paramref name="marker"/>.</summary>
    private static int Line(string code, string marker) =>
        code.ReplaceLineEndings("\n").Split('\n').Select((l, i) => (l, i)).First(x => x.l.Contains(marker, StringComparison.Ordinal)).i;

    private static async Task<ImpactedTestsResult> ImpactAsync(string path, string code, string marker, AdhocWorkspace? workspace = null)
    {
        using var own = new AdhocWorkspace();
        var line = Line(code, marker);
        var change = new ImpactedTestsChange(DocumentUris.FromPath(path), [new Protocol.Range(new Position(line, 0), new Position(line, 0))]);
        return await ImpactedTestsFeature.FindAsync(Solution(workspace ?? own), new ImpactedTestsParams([change]), TestContext.Current.CancellationToken);
    }

    private static async Task<string[]> TestsAsync(string marker, string path = "")
    {
        var result = await ImpactAsync(path.Length == 0 ? s_library : path, path.Length == 0 || path == s_library ? Library : Tests, marker);
        Assert.False(result.Unbounded, result.Reason);
        return [.. result.Tests.Select(t => t.Name)];
    }

    [Fact]
    public async Task An_edited_method_reaches_the_tests_that_call_it_through_an_interface()
    {
        Assert.Equal(["App.Tests.PricingTests.Cart_totals_through_the_interface"], await TestsAsync("public decimal Price(int quantity) =>"));
    }

    [Fact]
    public async Task A_property_reaches_its_readers_and_the_members_that_use_it()
    {
        Assert.Equal(
            ["App.Tests.PricingTests.Cart_totals_through_the_interface", "App.Tests.PricingTests.Unit_price_is_two"],
            await TestsAsync("public decimal UnitPrice"));
    }

    [Fact]
    public async Task An_override_reaches_the_tests_of_its_type_and_those_calling_the_base_member()
    {
        // Square.Area: called directly, and Describe calls Shape.Area, which Circle_described reaches.
        Assert.Equal(["App.Tests.ShapeTests.Circle_described", "App.Tests.ShapeTests.Square_area"], await TestsAsync("side * side"));
    }

    [Fact]
    public async Task A_generic_method_and_a_member_used_only_in_a_lambda()
    {
        Assert.Equal(["App.Tests.SequenceTests.Largest_of_strings"], await TestsAsync("public static T Largest<T>"));

        // Twice is used only in Doubled's lambda; Doubled in the test class's constructor, which stands for the class.
        Assert.Equal(
            ["App.Tests.SequenceTests.Always_true", "App.Tests.SequenceTests.Doubled_values", "App.Tests.SequenceTests.Largest_of_strings"],
            await TestsAsync("public static int Twice"));
    }

    [Fact]
    public async Task An_edited_test_is_itself_and_unused_code_reaches_nothing()
    {
        Assert.Equal(["App.Tests.ShapeTests.Square_area"], await TestsAsync("public void Square_area()", s_tests));
        Assert.Equal(["App.Tests.PricingTests.Cart_totals_through_the_interface"], await TestsAsync("[Fact]", s_tests)); // its attribute
        Assert.Empty(await TestsAsync("public int Nothing()"));

        // A helper no test calls.
        Assert.Empty(await TestsAsync("public static Cart NewCart()", s_tests));
    }

    [Fact]
    public async Task A_type_s_header_reaches_its_members_tests()
    {
        // Square's members, and through Shape.Area (which Square overrides) Describe's callers.
        Assert.Equal(["App.Tests.ShapeTests.Circle_described", "App.Tests.ShapeTests.Square_area"], await TestsAsync("public sealed class Square"));
    }

    [Fact]
    public async Task What_it_cannot_bound_says_why()
    {
        var usings = await ImpactAsync(s_library, Library, "using System.Linq;");
        Assert.True(usings.Unbounded);
        Assert.Equal("Library.cs changes lines 3–3 outside a type (its usings or namespace)", usings.Reason);

        var missing = await ImpactAsync(Path.Combine(s_folder, "App.Core", "Other.cs"), Library, "using System.Linq;");
        Assert.True(missing.Unbounded);
        Assert.Equal("Other.cs isn't in the solution's C# projects", missing.Reason);

        // A blank line changes nothing.
        using var workspace = new AdhocWorkspace();
        var blank = await ImpactedTestsFeature.FindAsync(Solution(workspace), new ImpactedTestsParams([new ImpactedTestsChange(DocumentUris.FromPath(s_library), [new Protocol.Range(new Position(3, 0), new Position(3, 0))])]), TestContext.Current.CancellationToken);
        Assert.False(blank.Unbounded, blank.Reason);
        Assert.Empty(blank.Tests);
    }

    [Fact]
    public async Task Tests_carry_their_document_and_name_range()
    {
        var result = await ImpactAsync(s_library, Library, "public static T Largest<T>");
        var test = Assert.Single(result.Tests);
        Assert.Equal(DocumentUris.FromPath(s_tests), test.Uri);
        Assert.Equal(Line(Tests, "public void Largest_of_strings"), test.Range.Start.Line);
    }
}
