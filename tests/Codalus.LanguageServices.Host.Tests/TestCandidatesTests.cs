using Codalus.LanguageServices.Host.Features;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Tests;

public class TestCandidatesTests
{
    private static TestCandidate[] Find(string source)
    {
        var text = SourceText.From(source);
        return TestCandidatesFeature.Find(CSharpSyntaxTree.ParseText(text).GetRoot(), text);
    }

    [Fact]
    public void Finds_xunit_nunit_mstest_and_tunit_tests()
    {
        var candidates = Find("""
            namespace Tests.Unit;

            public class XunitTests
            {
                [Fact] public void Plain() { }
                [Xunit.Theory, InlineData(1)] public void Data(int x) { }
                [SkippableFact] public void Custom() { }
                public void Helper() { }
            }

            [TestFixture]
            public class NUnitTests
            {
                [Test] public void One() { }
                [TestCase(1)] public void Cases(int x) { }
            }

            [TestClass]
            public class MSTests
            {
                [TestMethod] public void One() { }
                [DataTestMethod, DataRow(1)] public void Rows(int x) { }
            }

            public class TUnitTests
            {
                [Test, Arguments(1)] public async Task Args(int x) { }
            }

            public abstract class Base
            {
                [Fact] public void Inherited() { }
            }
            """);

        Assert.Equal(
            [
                "class Tests.Unit.XunitTests", "method Tests.Unit.XunitTests.Plain", "method Tests.Unit.XunitTests.Data*", "method Tests.Unit.XunitTests.Custom",
                "class Tests.Unit.NUnitTests", "method Tests.Unit.NUnitTests.One", "method Tests.Unit.NUnitTests.Cases*",
                "class Tests.Unit.MSTests", "method Tests.Unit.MSTests.One", "method Tests.Unit.MSTests.Rows*",
                "class Tests.Unit.TUnitTests", "method Tests.Unit.TUnitTests.Args*",
            ],
            candidates.Select(c => $"{c.Kind} {c.Type}{(c.Kind == TestCandidateKinds.Method ? "." + c.Name : string.Empty)}{(c.Parameterized ? "*" : string.Empty)}"));
        Assert.All(candidates, c => Assert.Equal("Tests.Unit", c.Namespace));
    }

    [Fact]
    public void Nested_and_generic_types_use_metadata_names()
    {
        var candidates = Find("""
            namespace A { namespace B {
                public class Outer
                {
                    public class Inner<T>
                    {
                        [Fact] public void Test() { }
                    }
                }
            } }
            """);

        var method = Assert.Single(candidates, c => c.Kind == TestCandidateKinds.Method);
        Assert.Equal("A.B.Outer+Inner`1", method.Type);
        Assert.Equal("A.B", method.Namespace);
    }

    [Fact]
    public void Ranges_cover_the_declaration_and_name()
    {
        var candidates = Find("""
            public class C
            {
                [Fact]
                public void Name() { }
            }
            """);

        var method = Assert.Single(candidates, c => c.Kind == TestCandidateKinds.Method);
        Assert.Null(method.Namespace);
        Assert.Equal(new Position(3, 4), method.Range.Start); // after the attributes
        Assert.Equal(new Position(3, 26), method.Range.End);
        Assert.Equal(new Position(3, 16), method.SelectionRange.Start);
        Assert.Equal(new Position(3, 20), method.SelectionRange.End);
    }

    // Stand-ins for the frameworks' packages: what makes an attribute a test's in each.
    private const string Frameworks = """
        namespace Xunit { public class FactAttribute : System.Attribute; public class TheoryAttribute : FactAttribute; }
        namespace NUnit.Framework.Interfaces { public interface ITestBuilder; public interface ISimpleTestBuilder; }
        namespace NUnit.Framework
        {
            public class TestAttribute : System.Attribute, Interfaces.ISimpleTestBuilder;
            public class TestCaseAttribute(int x) : System.Attribute, Interfaces.ITestBuilder;
        }
        namespace Microsoft.VisualStudio.TestTools.UnitTesting
        {
            public class TestClassAttribute : System.Attribute;
            public class TestMethodAttribute : System.Attribute;
        }
        namespace TUnit.Core { public class BaseTestAttribute : System.Attribute; public class TestAttribute : BaseTestAttribute; public class InheritsTestsAttribute : System.Attribute; }
        """;

    private static async Task<DocumentTestCandidates> FindInProjectAsync(string language, bool loading, params (string Name, string Text)[] files)
    {
        using var workspace = new AdhocWorkspace();
        var framework = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(), "Frameworks", "Frameworks", LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary), parseOptions: new CSharpParseOptions(LanguageVersion.Preview),
            metadataReferences: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]));
        var solution = framework.Solution.AddDocument(DocumentId.CreateNewId(framework.Id), "Frameworks.cs", Frameworks);
        CompilationOptions options = language == LanguageNames.VisualBasic
            ? new Microsoft.CodeAnalysis.VisualBasic.VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary, rootNamespace: "Root")
            : new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var project = ProjectId.CreateNewId();
        solution = solution.AddProject(ProjectInfo.Create(project, VersionStamp.Create(), "Tests", "Tests", language, compilationOptions: options,
            parseOptions: language == LanguageNames.CSharp ? new CSharpParseOptions(LanguageVersion.Preview) : null,
            projectReferences: [new ProjectReference(framework.Id)], metadataReferences: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]));
        foreach (var (name, text) in files)
        {
            solution = solution.AddDocument(DocumentId.CreateNewId(project), name, text, filePath: PathOf(name));
        }

        var result = await TestCandidatesFeature.FindAsync(solution, [new TextDocumentIdentifier(UriOf(files[0].Name))], loading, TestContext.Current.CancellationToken);
        return Assert.Single(result.Documents);
    }

    private static string PathOf(string name) => Path.Combine(Path.GetTempPath(), "codalus-candidates", name);

    private static string UriOf(string name) => DocumentUris.FromPath(PathOf(name));

    private static IEnumerable<string> Methods(DocumentTestCandidates document) =>
        document.Candidates.Where(c => c.Kind == TestCandidateKinds.Method).Select(c => $"{c.Type}.{c.Name}{(c.Parameterized ? "*" : string.Empty)}");

    [Fact]
    public async Task A_loaded_projects_inherited_tests_are_its_classes_own()
    {
        var found = await FindInProjectAsync(LanguageNames.CSharp, false,
            ("Tests.cs", """
                using Xunit;
                namespace T;
                public class Empty : Contract { }
                public class Mixed : Contract { [Fact] public void Own() { } public override void Virtual() { } public new void Hidden() { } }
                public abstract class StillAbstract : Contract { }
                public class Open<X> : Contract { }
                """),
            ("Contract.cs", """
                using Xunit;
                namespace T;
                public abstract class Contract
                {
                    [Fact]
                    public void Plain() { }
                    [Theory] public void Data(int x) { }
                    [Fact] public virtual void Virtual() { }
                    [Fact] protected void NotPublic() { }
                    public void Helper() { }
                }
                """));

        Assert.Equal(["T.Empty.Plain", "T.Empty.Data*", "T.Empty.Virtual", "T.Mixed.Own", "T.Mixed.Virtual", "T.Mixed.Plain", "T.Mixed.Data*"], Methods(found));

        // Where the base class declares it, after its attributes; an override is in the class itself.
        var plain = found.Candidates.Single(c => c is { Type: "T.Empty", Name: "Plain" });
        Assert.Equal(UriOf("Contract.cs"), plain.Uri);
        Assert.Equal(new Position(5, 4), plain.Range.Start);
        Assert.Equal(new Position(5, 16), plain.SelectionRange.Start);
        Assert.Null(found.Candidates.Single(c => c is { Type: "T.Mixed", Name: "Virtual" }).Uri);
        Assert.Equal([UriOf("Contract.cs")], found.DependsOn!);
    }

    [Fact]
    public async Task Inherited_tests_follow_each_frameworks_rule()
    {
        var found = await FindInProjectAsync(LanguageNames.CSharp, false, ("Tests.cs", """
            public abstract class MsBase { [Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod] public void Ms() { } }
            [Microsoft.VisualStudio.TestTools.UnitTesting.TestClass] public class MsYes : MsBase { }
            public class MsNo : MsBase { }
            public abstract class TUnitBase { [TUnit.Core.Test] public void T() { } }
            [TUnit.Core.InheritsTests] public class TUnitYes : TUnitBase { }
            public class TUnitNo : TUnitBase { }
            public class NUnitBase { [NUnit.Framework.TestCase(1)] public void N(int x) { } }
            public class NUnitYes : NUnitBase { }
            """));

        Assert.Equal(["MsYes.Ms", "TUnitYes.T", "NUnitBase.N*", "NUnitYes.N*"], Methods(found));
        Assert.Null(found.DependsOn);
    }

    [Fact]
    public async Task An_attribute_of_any_name_that_derives_from_a_frameworks_is_a_tests()
    {
        var found = await FindInProjectAsync(LanguageNames.CSharp, false,
            ("Tests.cs", """
                public class Ui
                {
                    [AvaloniaTest] public void Window() { }
                    [Slow] public void Slow() { }
                    [Rows] public void Rows() { }
                    [Unrelated] public void NotATest() { }
                }
                """),
            ("Attributes.cs", """
                public class AvaloniaTestAttribute : NUnit.Framework.TestAttribute;
                public class SlowAttribute : Xunit.FactAttribute;
                public class RowsAttribute : Xunit.TheoryAttribute;
                public class UnrelatedAttribute : System.Attribute;
                """));

        Assert.Equal(["Ui.Window", "Ui.Slow", "Ui.Rows*"], Methods(found));
        Assert.Contains(UriOf("Attributes.cs"), found.DependsOn!);
    }

    [Fact]
    public async Task Visual_Basic_inherits_tests_and_has_attributes_of_any_name_too()
    {
        var found = await FindInProjectAsync(LanguageNames.VisualBasic, false,
            ("Tests.vb", """
                Public Class Derived
                    Inherits Contract
                    <Slow> Public Sub Own()
                    End Sub
                End Class
                """),
            ("Contract.vb", """
                Public MustInherit Class Contract
                    <Xunit.Fact>
                    Public Sub Plain()
                    End Sub
                End Class
                Public Class SlowAttribute
                    Inherits Xunit.FactAttribute
                End Class
                """));

        Assert.Equal(["Root.Derived.Own", "Root.Derived.Plain"], Methods(found));
        Assert.Equal(new Position(2, 4), found.Candidates.Single(c => c.Name == "Plain").Range.Start);
    }

    [Fact]
    public async Task While_the_solution_loads_only_syntax_says_what_a_test_is()
    {
        var found = await FindInProjectAsync(LanguageNames.CSharp, true, ("Tests.cs", """
            public abstract class Base { [Xunit.Fact] public void Inherited() { } }
            public class Derived : Base { [Xunit.Fact] public void Own() { } }
            """));

        Assert.Equal(["Derived.Own"], Methods(found));
    }

    [Theory]
    [InlineData("public class C { [Fact] public void A() { } [SetUp] public void B() { } }", false)]
    [InlineData("public class C : IDisposable { [Fact, Trait(\"a\", \"b\")] public void A() { } }", false)]
    [InlineData("public class C : Xunit.IClassFixture<F> { [Theory, InlineData(1)] public void A(int x) { } }", false)]
    [InlineData("public class C : Base { }", true)]
    [InlineData("public class C { [Slow] public void A() { } }", true)]
    public void Only_a_base_class_or_an_unknown_attribute_needs_the_projects_compilation(string source, bool expected) =>
        Assert.Equal(expected, TestCandidatesFeature.NeedsSymbols(CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken).GetRoot(TestContext.Current.CancellationToken)));

    [Fact]
    public void The_type_outline_lists_public_methods_and_the_one_at_the_caret()
    {
        var source = """
            namespace App.Core
            {
                public class Outer
                {
                    public sealed class Calc(int seed)
                    {
                        public int Add(int a, int b) => a + b + seed;
                        internal async Task<string> LoadAsync(string path) => await File.ReadAllTextAsync(path);
                        private void Hidden() { }
                        public static Calc Create() => new(0);
                    }
                }
            }
            """;
        var text = SourceText.From(source);
        var root = CSharpSyntaxTree.ParseText(text, cancellationToken: TestContext.Current.CancellationToken).GetRoot(TestContext.Current.CancellationToken);

        var outline = TypeOutlineFeature.Outline(root, text, source.IndexOf("a + b", StringComparison.Ordinal))!;

        Assert.Equal("Calc", outline.Name);
        Assert.Equal("App.Core", outline.Namespace);
        Assert.Equal("Outer.Calc", outline.NestedName);
        Assert.False(outline.HasParameterlessConstructor); // a primary constructor with parameters
        Assert.Equal(["Add", "LoadAsync", "Create"], outline.Methods.Select(m => m.Name));
        Assert.Equal("Add", outline.SelectedMethod);
        Assert.Equal(["a:int", "b:int"], outline.Methods[0].Parameters.Select(p => p.Name + ":" + p.Type));
        Assert.True(outline.Methods[1].IsAsync);
        Assert.True(outline.Methods[2].IsStatic);
        Assert.Null(TypeOutlineFeature.Outline(root, text, 0)); // outside any type
    }
}
