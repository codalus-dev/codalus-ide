using Codalus.LanguageServices.Client;
using Codalus.LanguageServices.Protocol;

namespace Codalus.Workbench.Tests;

/// <summary>
/// F# tests read from their files (M96, ADR 0153). The expected names are the ones the runners reported for the same
/// code (xUnit, MSTest and Expecto's adapter, their TRX files), so a run's results land on the tests listed before it.
/// </summary>
public sealed class FSharpTestScannerTests
{
    private static string[] Methods(string code, string path = "/src/Tests.fs") =>
        [.. FSharpDeclarationScanner.Tests(code, path).Where(t => t.Kind == TestCandidateKinds.Method).Select(t => $"{t.Type} / {t.Name}{(t.Parameterized ? " *" : "")}")];

    [Fact]
    public void Xunit_functions_of_modules_and_members_of_types()
    {
        const string code = """"
            module Contoso.XTests

            open Xunit

            [<Fact>]
            let ``a plain fact`` () = Assert.True true

            [<Theory; InlineData(1); InlineData(2)>]
            let theory (x: int) = Assert.True(x > 0)

            [<Theory>]
            [<InlineData("[<Fact>]")>]
            let private ``two lists`` (s: string) = ()

            // [<Fact>]
            let notATest () = ()

            let helper = """[<Fact>] let no () = ()"""

            module Nested =
                [<Xunit.FactAttribute>]
                let inner () = ()

            [<SkippableFact>]
            let afterNested () = ()

            [<AvaloniaTheory>]
            let window (x: int) = ()

            [<Artifact>]
            let notATestEither () = ()

            type Klass(output: ITestOutputHelper) =
                let hidden = 1

                [<Fact(Skip = "later")>]
                member _.``in a class`` () = ()

                [<Fact>]
                static member Shared() = ()

            and Other() =
                [<Fact>]
                member this.Second() = ()

            type Dup = { A: int }

            module Dup =
                [<Fact>]
                let twice () = ()
            """";
        Assert.Equal(
            [
                "Contoso.XTests / a plain fact", "Contoso.XTests / theory *", "Contoso.XTests / two lists *", "Contoso.XTests+Nested / inner",
                "Contoso.XTests / afterNested", "Contoso.XTests / window *", "Contoso.XTests+Klass / in a class", "Contoso.XTests+Klass / Shared", "Contoso.XTests+Other / Second",
                "Contoso.XTests+DupModule / twice",
            ],
            Methods(code));
    }

    [Fact]
    public void Mstest_and_nunit_classes_in_a_namespace()
    {
        const string code = """
            namespace Contoso.Tests

            open Microsoft.VisualStudio.TestTools.UnitTesting

            [<TestClass>]
            type MathTests() =

                [<TestMethod>]
                member _.Adds() = Assert.AreEqual(2, 1 + 1)

                [<DataTestMethod>]
                [<DataRow(1)>]
                member _.Rows(x: int) = ()

                [<TestInitialize>]
                member _.Setup() = ()

            [<TestFixture>]
            module Numbers =
                [<TestCase(1, 2)>]
                [<TestCase(3, 4)>]
                let cases (a: int) (b: int) = ()

            namespace Contoso.More

            [<TestFixture>]
            type Fixture<'T>() =
                [<Test>]
                member _.Generic() = ()
            """;
        Assert.Equal(
            ["Contoso.Tests.MathTests / Adds", "Contoso.Tests.MathTests / Rows *", "Contoso.Tests.Numbers / cases *", "Contoso.More.Fixture`1 / Generic"], Methods(code));
        var classes = FSharpDeclarationScanner.Tests(code, "/src/Tests.fs").Where(t => t.Kind == TestCandidateKinds.Class).ToList();
        Assert.Equal([("MathTests", "Contoso.Tests"), ("Numbers", "Contoso.Tests"), ("Fixture`1", "Contoso.More")], classes.Select(c => (c.Name, c.Namespace!)));
        Assert.Equal((5, 5), (classes[0].SelectionRange.Start.Line, classes[0].SelectionRange.Start.Character));
    }

    [Fact]
    public void Expecto_tests_are_named_by_their_lists()
    {
        const string code = """
            module Tests

            open Expecto

            let notListed = testList "Loose" [ test "not in a Tests value" { () } ]

            [<Tests>]
            let shapes =
                testList "Shapes" [
                    test "adds [1; 2]" {
                        let xs = [ 1; 2 ]
                        Expect.equal xs.Length 2 "both"
                    }

                    testList "Inner list" [
                        testCase "deep" <| fun () -> ()
                        ptestCaseAsync "pending" <| async { () }
                        testCase "with \"quotes\"" <| fun () -> ()
                    ]

                    testCase "adds 1.5 (really)" <| fun () -> ()
                    testProperty "holds" <| fun (x: int) -> x = x
                    testPropertyWithConfig config "configured" <| fun (x: int) -> x = x
                    testCase $"computed {1}" <| fun () -> ()
                    testCase (name 1) <| fun () -> ()
                ]

            [<PTests>]
            let pending = testList "P" [ testTask "t" { () } ]

            [<Tests>]
            let alone = testCase "alone" <| fun () -> ()

            [<Tests>]
            let sequenced =
                testSequenced
                <| testList "S" [
                    test "in order" { () }
                ]

            [<Tests>]
            let computed = testList (string 1) [ test "unknown list" { () } ]
            """;
        Assert.Equal(
            [
                "Shapes / adds [1; 2]", "Shapes.Inner list / deep", "Shapes.Inner list / pending", "Shapes.Inner list / with \"quotes\"",
                "Shapes / adds 1.5 (really)", "Shapes / holds", "Shapes / configured", "P / t", "S / in order",
            ],
            Methods(code));

        // A list's place is its own, not its first test's: the two are run from their own lines.
        var found = FSharpDeclarationScanner.Tests(code, "/src/Tests.fs");
        Assert.Equal(8, found.Single(t => t is { Kind: TestCandidateKinds.Class, Type: "Shapes" }).Range.Start.Line);
        Assert.Equal(14, found.Single(t => t is { Kind: TestCandidateKinds.Class, Type: "Shapes.Inner list" }).Range.Start.Line);
        Assert.Equal(15, found.Single(t => t.Name == "deep").Range.Start.Line);
    }

    [Fact]
    public void A_programs_last_file_has_its_files_name_as_module() =>
        Assert.Equal(["Program / works"], Methods("open Xunit\n\n[<Fact>]\nlet works () = ()\n", "/src/program.fs"));

    [Theory]
    [InlineData("")]
    [InlineData("module A\n[<")]
    [InlineData("module A\n[<Fact>]")]
    [InlineData("module A\n[<Fact>]\nlet")]
    [InlineData("module A\n[<Fact")]
    [InlineData("module\n[<Fact>]\nlet x () = ()")]
    [InlineData("[<Tests>]\nlet t = testList")]
    [InlineData("[<Tests>]\nlet t = testList \"A\" ]]] [ test")]
    [InlineData("type [<Fact")]
    [InlineData("module A\nlet s = \"Tests [<")]
    public void Half_written_code_gives_no_error(string code) => _ = FSharpDeclarationScanner.Tests(code, "/src/A.fs");
}
