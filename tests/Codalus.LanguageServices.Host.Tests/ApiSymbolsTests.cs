using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>Both sides of an API comparison's differences (M84): the released assembly's declarations and the project's.</summary>
public sealed class ApiSymbolsTests(LanguageFixture fixture) : IClassFixture<LanguageFixture>
{
    [Fact]
    public async Task Each_difference_has_its_declaration_on_both_sides_and_its_released_definition()
    {
        var folder = Directory.CreateTempSubdirectory("codalus-api-symbols-").FullName;
        try
        {
            // What was released: Circle wasn't sealed, and had a Grow that's gone.
            var baseline = Path.Combine(folder, "Lib.dll");
            var emitted = CSharpCompilation.Create(
                "Lib",
                [CSharpSyntaxTree.ParseText("""namespace Lib { public class Circle { public void Grow(double factor) { } } }""", cancellationToken: TestContext.Current.CancellationToken)],
                [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(baseline, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));

            var project = fixture.File("src", "Lib", "Lib.csproj");
            string[] ids = ["T:Lib.Circle", "M:Lib.Circle.Grow(System.Double)", "M:Lib.Circle.Area", "T:Lib.Nowhere"];
            var symbols = (await fixture.Client.ApiSymbolsAsync(project, baseline, ids, TestContext.Current.CancellationToken)).Symbols;

            Assert.Equal(
                [
                    ("Circle", null, "public class Circle", "public sealed class Circle"),
                    ("Grow(double)", "Circle", "public void Grow(double factor)", null),
                    ("Area()", "Circle", null, "public override double Area()"),
                ],
                symbols.Select(s => (s.Name, s.ContainingType, s.Released, s.Current)));
            Assert.All(symbols, s => Assert.Equal("Lib", s.Namespace));

            var location = await fixture.Client.ApiReleasedDefinitionAsync(project, baseline, ids[1], TestContext.Current.CancellationToken);
            Assert.NotNull(location);
            var text = await fixture.Client.MetadataTextAsync(location.Uri, TestContext.Current.CancellationToken);
            Assert.Contains("Grow", text!.Text.Split('\n')[location.Range.Start.Line]);
            Assert.Null(await fixture.Client.ApiReleasedDefinitionAsync(project, baseline, ids[2], TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
