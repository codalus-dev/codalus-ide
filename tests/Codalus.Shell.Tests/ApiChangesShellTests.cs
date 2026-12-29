using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Codalus.Shell.ViewModels;
using Codalus.Shell.Views;
using Codalus.Tests;

namespace Codalus.Shell.Tests;

/// <summary>A library's API changes (M84) against its release on a folder feed, through the real build and language hosts.</summary>
public sealed class ApiChangesShellTests
{
    private const string Released = """
        namespace Contoso;
        public class Order { public void Ship(string to) { } public int Total() => 0; }
        public class Gone { }
        public enum Size { Small = 1, Large = 2 }
        """;

    private const string Now = """
        namespace Contoso;
        public class Order { public void Ship(string to, bool fast) { } public long Total() => 0; }
        public enum Size { Small = 1, Large = 3 }
        """;

    private static void Write(string root, string code, string version)
    {
        File.WriteAllText(Path.Combine(root, "Lib", "Lib.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <AssemblyName>Contoso.Lib</AssemblyName>
                <Version>{version}</Version>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(root, "Lib", "Api.cs"), code);
    }

    private static async Task<string> PrepareAsync(ShellFixture f, bool release)
    {
        f.Window.Width = 1400;
        f.Window.Height = 900;
        var root = Path.Combine(f.UserData, "api");
        Directory.CreateDirectory(Path.Combine(root, "Lib"));
        Directory.CreateDirectory(Path.Combine(root, "feed"));
        FixtureSdk.Pin(root);
        File.WriteAllText(Path.Combine(root, "Directory.Build.props"), "<Project><PropertyGroup><DisableTransitiveFrameworkReferenceDownloads>true</DisableTransitiveFrameworkReferenceDownloads></PropertyGroup></Project>");
        File.WriteAllText(Path.Combine(root, "Directory.Packages.props"), "<Project />");
        File.WriteAllText(Path.Combine(root, "nuget.config"), $"""
            <configuration>
              <config><add key="globalPackagesFolder" value="{Path.Combine(root, "packages")}" /></config>
              <packageSources><clear /><add key="contoso" value="{Path.Combine(root, "feed")}" /></packageSources>
              <packageSourceMapping><clear /></packageSourceMapping>
            </configuration>
            """);
        var solution = Path.Combine(root, "Contoso.slnx");
        File.WriteAllText(solution, """<Solution><Project Path="Lib/Lib.csproj" /></Solution>""");
        if (release)
        {
            Write(root, Released, "1.0.0");
            var start = new ProcessStartInfo("dotnet", ["pack", Path.Combine(root, "Lib", "Lib.csproj"), "-o", Path.Combine(root, "feed"), "-nologo", "-nodeReuse:false", "-p:UseSharedCompilation=false"]) { WorkingDirectory = root, RedirectStandardOutput = true };
            using var process = Process.Start(start)!;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, output);
        }

        Write(root, Now, "2.0.0");
        f.Shell.Trust.Trust(root);
        await f.Shell.OpenSolutionAsync(solution);
        await ShellFixture.PumpUntil(() => f.Shell.Languages.Status(ShellHost.CSharpLanguageId) is { State: "ready", Projects: 1 }, seconds: 180);
        return root;
    }

    private static string[] Listed(ShellFixture f, string project) =>
        [.. f.Shell.Languages.Diagnostics.For(project).Where(d => d.Source == ShellHost.ApiChangesSource).Select(d => $"{d.Code} {d.Message.Split(':')[0]}").Order(StringComparer.Ordinal)];

    [AvaloniaFact]
    public async Task Breaking_changes_show_both_declarations_are_listed_as_errors_and_can_be_accepted_with_a_reason()
    {
        await using var f = ShellFixture.Create();
        var root = await PrepareAsync(f, release: true);
        var project = Path.Combine(root, "Lib", "Lib.csproj");
        f.Shell.OpenApiChanges(project);
        var api = Assert.IsType<ApiChangesDocument>(f.Shell.Layout.ActiveDocument).ViewModel;
        await ShellFixture.PumpUntil(() => api is { IsLoading: false, Rows.Count: > 0 } || api.HasError, seconds: 180, () => api.Summary);
        Assert.Null(api.Error);
        Assert.Equal("Compared with Contoso.Lib 1.0.0.", api.Summary);
        Assert.Equal(["All 5", "Breaking 4", "Accepted 0", "Added 1"], api.Filters.Select(x => x.Label));
        Assert.Equal(["CP0001 Gone", "CP0002 Order.Ship(string)", "CP0002 Order.Total()", "CP0011 Size.Large"], Listed(f, project));

        // From the Error List to the change.
        await ShellFixture.PumpUntil(() => f.Shell.ErrorList.Rows.OfType<ErrorListRow>().Any(r => r.Code == "CP0001"));
        await f.Shell.ErrorList.OpenAsync(f.Shell.ErrorList.Rows.OfType<ErrorListRow>().Single(r => r.Code == "CP0001"));
        var gone = api.Rows.Single(r => r.Name == "Gone");
        Assert.Same(gone, api.Selected);
        Assert.Equal(("Removed", "public class Gone", null), (gone.Change, gone.Released, gone.Current));
        Assert.False(api.GoToCurrentCommand.CanExecute(null));

        // A reason is needed; the change moves to the accepted ones, out of the Error List and into the project's file.
        api.AcceptCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.Dialogs.Request is not null);
        Assert.NotNull(f.Shell.Dialogs.Request!.Validate!(" "));
        f.Shell.Dialogs.InputText = "Nobody used it";
        f.Shell.Dialogs.Buttons.Single(b => b.Label == "Accept").Command.Execute(null);
        await ShellFixture.PumpUntil(() => api.Filters[2].Count == 1);
        Assert.Contains("<!-- Nobody used it -->", File.ReadAllText(Path.Combine(root, "Lib", "CompatibilitySuppressions.xml")), StringComparison.Ordinal);
        Assert.Equal("Accepted: Nobody used it", api.Selected!.ReasonText);
        Assert.Equal(3, Listed(f, project).Length);
        Assert.Contains(f.Window.GetVisualDescendants().OfType<ApiChangesView>().Single().GetVisualDescendants().OfType<Button>(), b => b is { Name: "UndoAcceptButton" });

        api.UndoAcceptCommand.Execute(null);
        await ShellFixture.PumpUntil(() => api.Filters[1].Count == 4);
        Assert.False(File.Exists(Path.Combine(root, "Lib", "CompatibilitySuppressions.xml")));

        var large = api.Rows.Single(r => r.Name == "Size.Large");
        Assert.Equal(("Changed", "Large = 2", "Large = 3"), (large.Change, large.Released, large.Current));

        // Package validation's own messages, after a pack, lead to their changes too.
        Assert.Same(large, ApiChangesViewModel.Find(api.Rows, "CP0011", "Value of field 'Large' in enum 'Size' changed from '2' to '3'."));
        Assert.Equal("Order.Ship(string)", ApiChangesViewModel.Find(api.Rows, "CP0002", "Member 'void Contoso.Order.Ship(string)' exists on [Baseline] lib/net11.0/Contoso.Lib.dll but not on lib/net11.0/Contoso.Lib.dll")?.Name);

        // Another return type changes the member: it's there on both sides.
        api.Selected = api.Rows.Single(r => r.Name == "Order.Total()");
        Assert.Equal(("Changed", "public int Total()", "public long Total()"), (api.Selected.Change, api.Selected.Released, api.Selected.Current));
        Assert.StartsWith("The member has another type.", api.Selected.Explanation, StringComparison.Ordinal);
        api.GoToReleasedCommand.Execute(null);
        await ShellFixture.PumpUntil(() => f.Shell.ActiveEditor?.Model.Text.Text.Contains("class Order", StringComparison.Ordinal) == true, seconds: 60);
        Assert.Contains("Ship(string to)", f.Shell.ActiveEditor!.Model.Text.Text, StringComparison.Ordinal);

        f.Shell.Layout.CloseDocument(f.Shell.Layout.FindDocument<ApiChangesDocument>(ApiChangesDocument.IdOf(project))!);
        Assert.Empty(Listed(f, project));
    }

    [AvaloniaFact]
    public async Task A_library_that_was_never_released_says_so_and_offers_another_baseline()
    {
        await using var f = ShellFixture.Create();
        await PrepareAsync(f, release: false);
        await f.RunAsync("packages.compareApi"); // nothing is selected: the solution's only project
        var api = Assert.IsType<ApiChangesDocument>(f.Shell.Layout.ActiveDocument).ViewModel;

        // Cancelled as it starts, when the view shows: with nothing to build, the comparison is over in 200 ms, and on a
        // fast machine it began and ended between two looks at IsLoading (macOS CI, run 52483420276).
        var cancelled = false;
        void CancelFirst(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(api.IsLoading) && api.IsLoading)
            {
                api.PropertyChanged -= CancelFirst;
                api.CancelCommand.Execute(null);
                cancelled = true;
            }
        }

        api.PropertyChanged += CancelFirst;
        await ShellFixture.PumpUntil(() => cancelled && !api.IsLoading, seconds: 60);
        Assert.Equal((null, "Cancelled, so nothing was compared."), (api.Error, api.Summary));

        api.CompareCommand.Execute(null);
        await ShellFixture.PumpUntil(() => api is { IsLoading: false, HasError: true }, seconds: 120);
        Assert.StartsWith("No package source has a stable version of Contoso.Lib", api.Error, StringComparison.Ordinal);
        Assert.False(api.IsEmpty);
        Assert.True(api.ChangeBaselineCommand.CanExecute(null));
    }
}
