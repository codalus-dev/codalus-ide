using Codalus.Workbench.Scratches;

namespace Codalus.Workbench.Tests;

/// <summary>
/// M85: a C# scratch's project from the SDK's design-time build of the file-based app (<c>dotnet build app.cs
/// -getItem:CscCommandLineArgs</c>): its answer read, its failures said, and the arguments that make it.
/// </summary>
public sealed class FileBasedAppsTests
{
    // What the .NET 11 SDK writes for `dotnet build app.cs` with FileBasedApps.DesignTimeArguments (shortened: three of
    // the command line's items, each with only the metadata read).
    private const string Answer = """
        {
          "Properties": {
            "TargetFramework": "net11.0",
            "TargetPath": "/home/u/.local/share/dotnet/runfile/app-1f/bin/debug/app.dll"
          },
          "Items": {
            "CscCommandLineArgs": [
              { "Identity": "/reference:/home/u/.nuget/packages/humanizer.core/2.14.1/lib/net6.0/Humanizer.dll", "FullPath": "x" },
              { "Identity": "/out:/home/u/.local/share/dotnet/runfile/app-1f/obj/debug/app.dll" },
              { "Identity": "/refout:/home/u/.local/share/dotnet/runfile/app-1f/obj/debug/refint/app.dll" },
              { "Identity": "/scratches/app.cs" }
            ]
          }
        }
        """;

    [Fact]
    public void The_answer_gives_the_command_line_framework_program_and_outputs()
    {
        var inputs = FileBasedApps.Parse("/scratches/app.cs", 0, Answer.ReplaceLineEndings("\n"));

        Assert.Equal("net11.0", inputs.TargetFramework);
        Assert.Equal("/home/u/.local/share/dotnet/runfile/app-1f/bin/debug/app.dll", inputs.TargetPath);
        Assert.Equal(4, inputs.Arguments.Count);
        Assert.Equal("/scratches/app.cs", inputs.Arguments[3]);
        Assert.Equal("/home/u/.local/share/dotnet/runfile/app-1f/obj/debug/app.dll", inputs.OutputPath);
        Assert.Equal("/home/u/.local/share/dotnet/runfile/app-1f/obj/debug/refint/app.dll", inputs.OutputRefPath);
        Assert.Equal("/scratches/app.cs.csproj", inputs.ProjectPath); // the SDK's own name for it
    }

    [Fact]
    public void Text_before_the_answer_is_skipped_on_any_line_ending()
    {
        var output = "  Restored /scratches/app.cs.csproj (in 1.2 s).\r\n" + Answer.ReplaceLineEndings("\r\n");
        Assert.Equal("net11.0", FileBasedApps.Parse("/scratches/app.cs", 0, output).TargetFramework);
    }

    [Fact]
    public void A_failed_build_says_its_errors()
    {
        const string output = """
            /scratches/app.cs.csproj : error NU1101: Unable to find package Nope. No packages exist with this id in source(s): nuget.org
            /scratches/app.cs.csproj : error NU1101: Unable to find package Nope. No packages exist with this id in source(s): nuget.org
            """;
        var error = Assert.Throws<FileBasedAppException>(() => FileBasedApps.Parse("/scratches/app.cs", 1, output));
        Assert.Contains("NU1101", error.Message, StringComparison.Ordinal);
        Assert.Single(error.Message.Split(Environment.NewLine)); // said once
    }

    [Fact]
    public void An_answer_with_no_command_line_is_a_failure_not_an_empty_project()
    {
        // What came back, before NonExistentFile, after Debug Scratch's build had made CoreCompile up to date.
        const string output = """
            {
              "Properties": { "TargetFramework": "net11.0", "TargetPath": "/x/app.dll" },
              "Items": { "CscCommandLineArgs": [] }
            }
            """;
        var error = Assert.Throws<FileBasedAppException>(() => FileBasedApps.Parse("/scratches/app.cs", 0, output.ReplaceLineEndings("\n")));
        Assert.Contains("no compiler command line", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_design_time_build_runs_CoreCompile_without_compiling()
    {
        var arguments = FileBasedApps.DesignTimeArguments("/scratches/app.cs");
        Assert.Equal(["build", "/scratches/app.cs"], arguments.Take(2));
        Assert.Contains("-p:SkipCompilerExecution=true", arguments);
        Assert.Contains("-p:ProvideCommandLineArgs=true", arguments);
        Assert.Contains("-p:NonExistentFile=__NonExistentSubDir__/__NonExistentFile__", arguments); // even when up to date
        Assert.Contains("-getItem:CscCommandLineArgs", arguments);
    }

    [Fact]
    public async Task The_user_dotnet_runs_once_in_the_file_folder()
    {
        var calls = new List<(string Program, IReadOnlyList<string> Arguments, string? Directory)>();
        var apps = new FileBasedApps(() => "/usr/bin/dotnet", (program, arguments, directory, _) =>
        {
            calls.Add((program, arguments, directory));
            return Task.FromResult((0, Answer.ReplaceLineEndings("\n")));
        });

        var inputs = await apps.DesignTimeBuildAsync(Path.Combine(Path.GetTempPath(), "s", "app.cs"), TestContext.Current.CancellationToken);

        Assert.Equal("net11.0", inputs.TargetFramework);
        var call = Assert.Single(calls);
        Assert.Equal("/usr/bin/dotnet", call.Program);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "s"), call.Directory);
    }
}
