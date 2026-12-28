using Codalus.Projects.Protocol;
using Codalus.Workbench.Packages;

namespace Codalus.Workbench.Tests;

/// <summary>Accepting a library's breaking changes in the file the SDK's package validation reads (M84).</summary>
public sealed class ApiSuppressionsTests : IDisposable
{
    private static readonly ApiChange s_gone = new("CP0001", "T:Contoso.Gone", ApiChange.Removed, Breaking: true);
    private static readonly ApiChange s_ship = new("CP0002", "M:Contoso.Order.Ship(System.String)", ApiChange.Removed, Breaking: true);
    private static readonly ApiChange s_fresh = new("CP0001", "T:Contoso.Fresh", ApiChange.Added, Breaking: false);
    private static readonly ApiFrameworkComparison s_net10 = Framework("net10.0", s_gone, s_ship, s_fresh);
    private static readonly ApiFrameworkComparison s_standard = Framework("netstandard2.0", s_gone);

    private readonly string _folder = Directory.CreateTempSubdirectory("codalus-suppressions-").FullName;

    private string File => Path.Combine(_folder, "CompatibilitySuppressions.xml");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static ApiFrameworkComparison Framework(string name, params ApiChange[] changes) =>
        new(name, name, null, null, changes, $"lib/{name}/Contoso.dll", $"lib/{name}/Contoso.dll");

    private IReadOnlyList<ApiDifference> Differences() =>
        ApiComparison.Differences(new ApiComparisonResult(new ApiBaseline("Contoso", "1.0.0", null, false), [s_net10, s_standard], [], null), ApiSuppressions.Load(File));

    [Fact]
    public void An_accepted_change_is_written_with_its_reason_and_taken_back()
    {
        Assert.Equal([("T:Contoso.Gone", 2, true), ("M:Contoso.Order.Ship(System.String)", 1, true), ("T:Contoso.Fresh", 1, false)], Differences().Select(d => (d.SymbolId, d.Frameworks.Count, d.IsBreaking)));

        ApiSuppressions.Accept(File, [(s_ship, s_net10)], "Replaced by  Ship(string, bool)\n-- since 2.0");
        Assert.Equal(
            """
            <?xml version="1.0" encoding="utf-8"?>
            <!-- https://learn.microsoft.com/dotnet/fundamentals/package-validation/diagnostic-ids -->
            <Suppressions>
              <!-- Replaced by Ship(string, bool) - - since 2.0 -->
              <Suppression>
                <DiagnosticId>CP0002</DiagnosticId>
                <Target>M:Contoso.Order.Ship(System.String)</Target>
                <Left>lib/net10.0/Contoso.dll</Left>
                <Right>lib/net10.0/Contoso.dll</Right>
                <IsBaselineSuppression>true</IsBaselineSuppression>
              </Suppression>
            </Suppressions>
            """.ReplaceLineEndings(),
            System.IO.File.ReadAllText(File));
        var ship = Differences()[1];
        Assert.Equal((true, false, "Replaced by Ship(string, bool) - - since 2.0"), (ship.IsAccepted, ship.IsBreaking, ship.Reason));

        // One framework of two: the change still breaks in the other.
        ApiSuppressions.Accept(File, [(s_gone, s_net10)], "");
        Assert.True(Differences()[0].IsBreaking);
        ApiSuppressions.Accept(File, [(s_gone, s_net10), (s_gone, s_standard)], "");
        Assert.Equal((true, ""), (Differences()[0].IsAccepted, Differences()[0].Reason));
        Assert.Equal(3, ApiSuppressions.Load(File)!.Root!.Elements().Count());

        ApiSuppressions.Remove(File, [(s_ship, s_net10)]);
        Assert.DoesNotContain("Ship", System.IO.File.ReadAllText(File));
        ApiSuppressions.Remove(File, [(s_gone, s_net10), (s_gone, s_standard)]);
        Assert.False(System.IO.File.Exists(File));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void A_file_keeps_its_line_endings_on_every_platform(string newline)
    {
        ApiSuppressions.Accept(File, [(s_ship, s_net10)], "");
        System.IO.File.WriteAllText(File, System.IO.File.ReadAllText(File).ReplaceLineEndings(newline));

        ApiSuppressions.Accept(File, [(s_gone, s_net10)], "Gone on purpose");
        AssertLineEndings();
        ApiSuppressions.Remove(File, [(s_ship, s_net10)]);
        AssertLineEndings();

        void AssertLineEndings()
        {
            var text = System.IO.File.ReadAllText(File);
            Assert.Equal(text.ReplaceLineEndings(newline), text);
        }
    }

    [Fact]
    public void A_file_that_the_sdk_wrote_keeps_what_it_has()
    {
        // A suppression without its assemblies is for all of them; one of another check isn't the baseline's.
        System.IO.File.WriteAllText(File, """
            <?xml version="1.0" encoding="utf-8"?>
            <!-- https://learn.microsoft.com/dotnet/fundamentals/package-validation/diagnostic-ids -->
            <Suppressions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <Suppression>
                <DiagnosticId>CP0001</DiagnosticId>
                <Target>T:Contoso.Gone</Target>
                <IsBaselineSuppression>true</IsBaselineSuppression>
              </Suppression>
              <Suppression>
                <DiagnosticId>CP0002</DiagnosticId>
                <Target>M:Contoso.Order.Ship(System.String)</Target>
              </Suppression>
            </Suppressions>
            """);
        Assert.Equal([true, false, false], Differences().Select(d => d.IsAccepted));

        ApiSuppressions.Accept(File, [(s_ship, s_net10)], "Unused");
        var text = System.IO.File.ReadAllText(File);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- https", text.ReplaceLineEndings("\n"));
        Assert.Contains("xmlns:xsi", text);
        Assert.Equal(3, ApiSuppressions.Load(File)!.Root!.Elements().Count());
        Assert.True(Differences()[1].IsAccepted);
    }
}
