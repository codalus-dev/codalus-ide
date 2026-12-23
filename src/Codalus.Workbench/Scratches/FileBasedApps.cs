using System.Text.Json;
using Codalus.Workbench.Setup;

namespace Codalus.Workbench.Scratches;

/// <summary>
/// What the SDK makes of a C# file-based app (<c>dotnet run app.cs</c>, .NET 10 and later): the compiler's command line
/// for the language service, and the program its build writes.
/// </summary>
public sealed record FileBasedAppInputs(string File, string TargetFramework, IReadOnlyList<string> Arguments, string? TargetPath)
{
    /// <summary>
    /// The project the language service knows the file by: the SDK's own name for the project it makes from the file
    /// (<c>app.cs.csproj</c> beside it; it isn't written).
    /// </summary>
    public string ProjectPath => File + ".csproj";

    /// <summary>The compiler's output (<c>/out:</c>), in the SDK's folder for the app.</summary>
    public string? OutputPath => Value("/out:");

    /// <summary>The compiler's reference assembly (<c>/refout:</c>).</summary>
    public string? OutputRefPath => Value("/refout:");

    private string? Value(string prefix) =>
        Arguments.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal)) is { } argument ? argument[prefix.Length..].Trim('"') : null;
}

/// <summary>The SDK couldn't say what a file-based app compiles: its words, for the Output window.</summary>
public sealed class FileBasedAppException(string message) : Exception(message);

/// <summary>
/// C# file-based apps through the user's <c>dotnet</c> (M85, ADR 0145): one process per question, its answer read as
/// MSBuild's JSON (<c>-getItem</c>, <c>-getProperty</c>). The design-time build restores the file's <c>#:package</c>
/// directives and writes the files the compiler reads (global usings, the generated <c>.editorconfig</c>) into the SDK's
/// own folder for the app, but compiles nothing.
/// </summary>
public sealed class FileBasedApps(Func<string> dotnet, ProcessRunner? run = null)
{
    // A first restore downloads packages: minutes on a slow connection.
    private readonly ProcessRunner _run = run ?? ((program, arguments, directory, ct) => EnvironmentCheck.RunProcessAsync(program, arguments, directory, TimeSpan.FromMinutes(5), ct));

    /// <summary>The arguments of the design-time build of <paramref name="file"/>.</summary>
    public static IReadOnlyList<string> DesignTimeArguments(string file) =>
    [
        "build", file,
        "-nologo",
        "-p:DesignTimeBuild=true",
        "-p:SkipCompilerExecution=true",
        "-p:ProvideCommandLineArgs=true",
        "-p:BuildProjectReferences=false",
        // CoreCompile runs (to give its command line) even when the app's last build is up to date, as in the classic
        // IDE's design-time builds: without it, a scratch built by Debug Scratch came back with no command line.
        "-p:NonExistentFile=__NonExistentSubDir__/__NonExistentFile__",
        "-t:Compile",
        "-getItem:CscCommandLineArgs",
        "-getProperty:TargetFramework",
        "-getProperty:TargetPath",
    ];

    /// <summary>The compiler's command line for <paramref name="file"/>, after a restore of its packages.</summary>
    public async Task<FileBasedAppInputs> DesignTimeBuildAsync(string file, CancellationToken cancellationToken)
    {
        var (exitCode, output) = await _run(dotnet(), DesignTimeArguments(file), Path.GetDirectoryName(file), cancellationToken).ConfigureAwait(false);
        return Parse(file, exitCode, output);
    }

    /// <summary>Reads the design-time build's answer: MSBuild's JSON, or its errors when it failed.</summary>
    public static FileBasedAppInputs Parse(string file, int exitCode, string output)
    {
        var start = output.IndexOf("{\n", StringComparison.Ordinal) is var lf and >= 0 ? lf : output.IndexOf("{\r\n", StringComparison.Ordinal);
        var end = output.LastIndexOf('}');
        if (exitCode == 0 && start >= 0 && end > start)
        {
            try
            {
                using var document = JsonDocument.Parse(output.AsMemory(start, end - start + 1));
                var root = document.RootElement;
                var arguments = new List<string>();
                if (root.TryGetProperty("Items", out var items) && items.TryGetProperty("CscCommandLineArgs", out var args) && args.ValueKind == JsonValueKind.Array)
                {
                    foreach (var arg in args.EnumerateArray())
                    {
                        if (arg.TryGetProperty("Identity", out var identity) && identity.GetString() is { } text)
                        {
                            arguments.Add(text);
                        }
                    }
                }

                string? Property(string name) =>
                    root.TryGetProperty("Properties", out var properties) && properties.TryGetProperty(name, out var value) && value.GetString() is { Length: > 0 } text ? text : null;

                if (arguments.Count > 0)
                {
                    return new FileBasedAppInputs(file, Property("TargetFramework") ?? string.Empty, arguments, Property("TargetPath"));
                }

                throw new FileBasedAppException($"dotnet build gave no compiler command line for {Path.GetFileName(file)}.");
            }
            catch (JsonException)
            {
                // Not MSBuild's answer: said below, with what it wrote.
            }
        }

        var errors = output.Split('\n').Select(l => l.Trim()).Where(l => l.Contains(" error ", StringComparison.Ordinal) || l.StartsWith("error", StringComparison.OrdinalIgnoreCase)).Distinct().Take(5).ToList();
        throw new FileBasedAppException(errors.Count > 0
            ? string.Join(Environment.NewLine, errors)
            : output.Trim() is { Length: > 0 } all ? all : $"dotnet build ended with exit code {exitCode}.");
    }
}
