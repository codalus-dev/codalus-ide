using System.Collections.Concurrent;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host;

/// <summary>
/// Turns a design-time compiler command line (<see cref="ProjectData"/>) into what Roslyn needs: options, documents,
/// metadata references (shared across projects), analyzer references, and references that stand for other projects.
/// </summary>
internal sealed class ProjectLoader
{
    private readonly ConcurrentDictionary<string, MetadataEntry> _metadata = new(Paths.Comparer);

    /// <summary>
    /// A file's reference while its date stands, and the same reference with aliases or embedded interop types
    /// (<c>/reference:Alias=x.dll</c>, <c>/link:</c>), each made once: a new one at every update was a changed list of
    /// references, so the project's compilation was dropped each time another project changed.
    /// </summary>
    private sealed record MetadataEntry(DateTime Stamp, PortableExecutableReference Reference)
    {
        public ConcurrentDictionary<MetadataReferenceProperties, MetadataReference> Derived { get; } = new();
    }
    private readonly Lock _analyzersGate = new();
    private readonly Dictionary<string, (FileStamp Stamp, AnalyzerFileReference Reference)> _analyzers = new(Paths.Comparer);
    private readonly AnalyzerLoader _analyzerLoader = new();

    public event EventHandler<string>? Log;

    /// <summary>A parsed project. <see cref="OutputReferences"/> are references to files that may be other projects' outputs.</summary>
    public sealed record Parsed(
        ProjectData Data,
        CompilationOptions CompilationOptions,
        ParseOptions ParseOptions,
        string AssemblyName,
        IReadOnlyList<(string Path, IReadOnlyList<string> Folders)> Sources,
        IReadOnlyList<string> AdditionalFiles,
        IReadOnlyList<string> AnalyzerConfigFiles,
        IReadOnlyList<(string Path, MetadataReferenceProperties Properties)> References,
        IReadOnlyList<AnalyzerReference> Analyzers)
    {
        /// <summary>
        /// Every analyzer the command line names, those that don't exist among them: a source generator the solution
        /// builds isn't there before its first build (a fresh clone, #943).
        /// </summary>
        public IReadOnlyList<string> AnalyzerPaths { get; init; } = [];

        /// <summary>The compiler's output (<c>/out:</c>, in <c>obj/</c>): rewritten by every build of the project.</summary>
        public string? IntermediateAssembly { get; init; }

        /// <summary>The compiler's reference assembly (<c>/refout:</c>), when the project produces one.</summary>
        public string? IntermediateRefAssembly { get; init; }

        /// <summary>The documentation file the build writes (<c>/doc:</c>), when it writes one.</summary>
        public string? DocumentationFile { get; init; }
    }

    /// <summary>Roslyn's language name of a design-time build's language: C# and Visual Basic (M35); null for others.</summary>
    public static string? RoslynLanguage(string language) => language switch
    {
        "C#" => LanguageNames.CSharp,
        "VB" when VisualBasicPart.IsAvailable => LanguageNames.VisualBasic, // without the Visual Basic workload, not this host's (ADR 0140)
        _ => null,
    };

    /// <summary>
    /// The analyzers looked at in one update or refresh, by path (null: missing): the projects name the same hundreds of
    /// files, each looked at once.
    /// </summary>
    public sealed class AnalyzerPass
    {
        internal ConcurrentDictionary<string, AnalyzerReference?> Seen { get; } = new(Paths.Comparer);
    }

    /// <summary>Parses C# and Visual Basic command lines (<c>csc</c>'s, <c>vbc</c>'s); other languages aren't this host's (null).</summary>
    public Parsed? Parse(ProjectData data, AnalyzerPass? pass = null)
    {
        if (RoslynLanguage(data.Language) is not { } language)
        {
            if (data.Language == "VB")
            {
                Log?.Invoke(this, $"{Path.GetFileName(data.Path)}: not loaded, Visual Basic isn't here (the Visual Basic workload, ADR 0140).");
            }

            return null;
        }

        var directory = Path.GetDirectoryName(data.Path)!;
        CommandLineArguments args = language == LanguageNames.VisualBasic
            ? ParseVisualBasic(data.Arguments, directory)
            : CSharpCommandLineParser.Default.Parse(data.Arguments, directory, sdkDirectory: null);
        foreach (var error in args.Errors.Where(e => e.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error))
        {
            Log?.Invoke(this, $"{Path.GetFileName(data.Path)}: {error.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}");
        }

        var options = args.CompilationOptions
            .WithMetadataReferenceResolver(null)
            .WithXmlReferenceResolver(new XmlFileResolver(directory))
            .WithSourceReferenceResolver(new SourceFileResolver([], directory))
            .WithStrongNameProvider(new DesktopStrongNameProvider([]))
            .WithAssemblyIdentityComparer(DesktopAssemblyIdentityComparer.Default);

        var sources = args.SourceFiles
            .Select(f => (Path.GetFullPath(f.Path), Folders(directory, f.Path)))
            .DistinctBy(f => f.Item1, Paths.Comparer)
            .Select(f => (f.Item1, (IReadOnlyList<string>)f.Item2))
            .ToList();
        var references = args.MetadataReferences
            .Select(r => (Path.GetFullPath(Path.Combine(directory, r.Reference)), r.Properties))
            .DistinctBy(r => r.Item1, Paths.Comparer)
            .ToList();
        var analyzerPaths = args.AnalyzerReferences
            .Select(a => SdkAnalyzers.Resolve(Path.GetFullPath(Path.Combine(directory, a.FilePath)), message => Log?.Invoke(this, message)))
            .OfType<string>()
            .Distinct(Paths.Comparer)
            .ToList();

        return new Parsed(
            data,
            options,
            // Without /doc the compiler ignores documentation comments; the IDE needs them (Quick Info, signature help).
            args.ParseOptions.DocumentationMode == DocumentationMode.None ? args.ParseOptions.WithDocumentationMode(DocumentationMode.Parse) : args.ParseOptions,
            args.CompilationName ?? Path.GetFileNameWithoutExtension(args.OutputFileName) ?? data.Name,
            sources,
            [.. args.AdditionalFiles.Select(f => Path.GetFullPath(f.Path)).Distinct(Paths.Comparer)],
            [.. args.AnalyzerConfigPaths.Select(Path.GetFullPath).Distinct(Paths.Comparer)],
            references,
            Analyzers(analyzerPaths, [], pass ?? new AnalyzerPass()))
        {
            AnalyzerPaths = analyzerPaths,
            IntermediateAssembly = args.OutputFileName is { Length: > 0 } output && args.OutputDirectory is { Length: > 0 } outputDirectory
                ? Path.GetFullPath(Path.Combine(outputDirectory, output))
                : null,
            IntermediateRefAssembly = args.OutputRefFilePath is { Length: > 0 } refOutput ? Path.GetFullPath(Path.Combine(directory, refOutput)) : null,
            DocumentationFile = args.DocumentationPath is { Length: > 0 } documentation ? Path.GetFullPath(Path.Combine(directory, documentation)) : null,
        };
    }

    /// <summary>
    /// vbc's arguments as its parser expects them. A define keeps the response file's quoting
    /// (<c>/define:"CONFIG=\"Debug\",…"</c>), which a shell would have removed, so it's split again as a command line;
    /// MSBuild on Linux and macOS also turns the backslash of <c>\"</c> into a slash (its path normalization of item
    /// specs), so its <c>/"</c> is put back first. Other arguments are left as they are.
    /// </summary>
    /// <summary><c>vbc</c>'s command line: a method of its own, which names Visual Basic's types (<see cref="VisualBasicPart"/>).</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "A Visual Basic type in its signature would be loaded by its C# callers (VisualBasicPart).")]
    private static CommandLineArguments ParseVisualBasic(IReadOnlyList<string> arguments, string directory) =>
        Microsoft.CodeAnalysis.VisualBasic.VisualBasicCommandLineParser.Default.Parse(VisualBasicArguments(arguments), directory, sdkDirectory: null);

    internal static IEnumerable<string> VisualBasicArguments(IReadOnlyList<string> arguments)
    {
        foreach (var argument in arguments)
        {
            if (argument.StartsWith("/define:", StringComparison.OrdinalIgnoreCase) || argument.StartsWith("-define:", StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith("/d:", StringComparison.OrdinalIgnoreCase) || argument.StartsWith("-d:", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var part in CommandLineParser.SplitCommandLineIntoArguments(argument.Replace("/\"", "\\\"", StringComparison.Ordinal), removeHashComments: false))
                {
                    yield return part;
                }
            }
            else
            {
                yield return argument;
            }
        }
    }

    /// <summary>
    /// A metadata reference to a file, shared by every project that references it while the file is unchanged, with the
    /// assembly's XML documentation (<see cref="DocumentationFiles"/>) when it has some.
    /// </summary>
    public MetadataReference? Metadata(string path, MetadataReferenceProperties properties)
    {
        DateTime stamp;
        try
        {
            stamp = File.GetLastWriteTimeUtc(path);
            if (stamp.Year < 1700)
            {
                return null; // missing
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        MetadataEntry entry;
        try
        {
            entry = _metadata.AddOrUpdate(
                path,
                p => new MetadataEntry(stamp, Reference(p, stamp)),
                (p, existing) => existing.Stamp == stamp ? existing : new MetadataEntry(stamp, Reference(p, stamp)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return null; // unreadable now (being replaced, not an assembly): nothing kept, asked again next time
        }

        return properties == MetadataReferenceProperties.Assembly ? entry.Reference
            : entry.Derived.GetOrAdd(properties, static (p, reference) => reference.WithProperties(p), entry.Reference);
    }

    private static PortableExecutableReference Reference(string path, DateTime stamp) =>
        s_shared.TryGetValue(path, out var shared) && shared.Stamp == stamp ? shared.Reference
            : MapsPackages && IsPackageAssembly(path) ? Mapped(path)
            : MetadataReference.CreateFromFile(path, documentation: DocumentationFiles.For(path, System.Globalization.CultureInfo.CurrentUICulture));

    /// <summary>
    /// Whether a restored package's assemblies are mapped rather than read into memory: they never change in place (a
    /// new version is another folder), so the C# host maps them, as the compiler does, instead of keeping a copy of every
    /// package's bytes in its own memory. Not on Windows, where a mapped file can't be deleted (<c>dotnet nuget locals
    /// all --clear</c> would fail while the IDE runs). <c>CODALUS_MAP_PACKAGES=0</c> turns it off.
    /// </summary>
    internal static bool MapsPackages { get; } = !OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("CODALUS_MAP_PACKAGES") != "0";

    /// <summary>An assembly in a restored package's folder: one of its parents has the <c>.nupkg.metadata</c> NuGet writes.</summary>
    internal static bool IsPackageAssembly(string path)
    {
        var directory = Path.GetDirectoryName(path);
        for (var i = 0; i < 6 && directory is not null; i++, directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, ".nupkg.metadata")))
            {
                return true;
            }

            if (Path.GetFileName(directory) is "bin" or "obj")
            {
                return false; // a project's output, rewritten by builds
            }
        }

        return false;
    }

    /// <summary>A package assembly mapped, its metadata read now so that a broken file fails here, as a read one does.</summary>
    private static PortableExecutableReference Mapped(string path)
    {
        var documentation = DocumentationFiles.For(path, System.Globalization.CultureInfo.CurrentUICulture);
        var metadata = AssemblyMetadata.CreateFromFile(path);
        try
        {
            _ = metadata.GetModules()[0].GetMetadataReader();
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException)
        {
            // Not an assembly: unmapped, and read as anywhere else, so the compiler reports it (CS0009) on every OS
            // (Windows CI, PR #537's run 45527942398: the mapped path had dropped it instead).
            metadata.Dispose();
            return MetadataReference.CreateFromFile(path, documentation: documentation);
        }

        return metadata.GetReference(documentation: documentation, filePath: path);
    }

    /// <summary>
    /// References made once for the host (Miscellaneous Files' reference pack, <see cref="Share"/>), taken by the
    /// projects that reference the same unchanged files instead of reading each assembly a second time.
    /// </summary>
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, PortableExecutableReference Reference)> s_shared = new(Paths.Comparer);

    /// <summary>Offers <paramref name="references"/> to every project that references the same files while they're unchanged.</summary>
    internal static void Share(IEnumerable<MetadataReference> references)
    {
        foreach (var reference in references.OfType<PortableExecutableReference>())
        {
            if (reference.FilePath is { } path)
            {
                try
                {
                    s_shared[path] = (File.GetLastWriteTimeUtc(path), reference);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>
    /// The references of the analyzers at <paramref name="paths"/> that exist, each the same one while its file (and what
    /// it loaded) is unchanged, and a new one after a build rewrote it: Roslyn then runs the new generator. One that's
    /// gone keeps its reference in <paramref name="before"/> (a Clean, a build replacing it), as its generated code would
    /// otherwise turn into errors until the next build.
    /// </summary>
    public IReadOnlyList<AnalyzerReference> Analyzers(IReadOnlyList<string> paths, IReadOnlyList<AnalyzerReference> before, AnalyzerPass pass) =>
    [
        .. paths
            .Select(path => pass.Seen.GetOrAdd(path, Analyzer) ?? before.FirstOrDefault(b => Paths.Comparer.Equals(b.FullPath, path)))
            .OfType<AnalyzerReference>(),
    ];

    private AnalyzerFileReference? Analyzer(string path)
    {
        // Projects are read in parallel: one path's reference (with its failure handler) is made once.
        lock (_analyzersGate)
        {
            var stamp = FileStamp.Of(path);
            if (stamp.IsMissing)
            {
                return null;
            }

            if (_analyzers.TryGetValue(path, out var known) && known.Stamp == stamp && _analyzerLoader.IsCurrent(path))
            {
                return known.Reference;
            }

            // Every analyzer the projects name is where another's dependency may be (the compiler's own resolution).
            _analyzerLoader.AddDependencyLocation(path);
            var reference = new AnalyzerFileReference(path, new ReferenceLoader(_analyzerLoader));
            reference.AnalyzerLoadFailed += (_, e) => Log?.Invoke(this, AnalyzerFailure(Path.GetFileName(path), e));
            _analyzers[path] = (stamp, reference);
            return reference;
        }
    }

    /// <summary>
    /// The loader of one reference. Two references with the same path and loader are equal to Roslyn, which would keep
    /// the old generator after a build: each has its own.
    /// </summary>
    private sealed class ReferenceLoader(AnalyzerLoader loader) : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) => loader.AddDependencyLocation(fullPath);

        public System.Reflection.Assembly LoadFromPath(string fullPath) => loader.LoadFromPath(fullPath);
    }

    /// <summary>
    /// Why an analyzer or source generator didn't load. One built for a newer compiler than the host's Roslyn (a new
    /// SDK's Razor generator, ADR 0025) loads only once Codalus catches up: its diagnostics and code are missing.
    /// </summary>
    internal static string AnalyzerFailure(string file, AnalyzerLoadFailureEventArgs e) =>
        e.ErrorCode == AnalyzerLoadFailureEventArgs.FailureErrorCode.ReferencesNewerCompiler && e.ReferencedCompilerVersion is { } needed
            ? $"Analyzer {file} needs version {needed} of the C# compiler, and this version of Codalus has {typeof(Compilation).Assembly.GetName().Version}. "
                + "Its diagnostics and generated code are missing until Codalus is updated."
            : $"Analyzer {file}: {e.Message}";

    /// <summary>Folders of a source file relative to the project directory (none for files outside it).</summary>
    private static string[] Folders(string projectDirectory, string file)
    {
        var relative = Path.GetRelativePath(projectDirectory, Path.GetFullPath(Path.Combine(projectDirectory, file)));
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return [];
        }

        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts[..^1];
    }
}

internal static class Paths
{
    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

/// <summary>A file's time written and length, to see that it was rewritten; the default value when it's missing.</summary>
internal readonly record struct FileStamp(long Written, long Length)
{
    public bool IsMissing => this == default;

    public static FileStamp Of(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileStamp(info.LastWriteTimeUtc.Ticks, info.Length) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }
}

/// <summary>Conversions between LSP positions (UTF-16 line/character, like Roslyn's) and offsets.</summary>
internal static class Positions
{
    public static int ToOffset(SourceText text, Position position)
    {
        if (position.Line >= text.Lines.Count)
        {
            return text.Length;
        }

        var line = text.Lines[Math.Max(0, position.Line)];
        return Math.Min(line.Start + Math.Max(0, position.Character), line.End);
    }

    public static Position ToPosition(SourceText text, int offset)
    {
        var line = text.Lines.GetLinePosition(Math.Clamp(offset, 0, text.Length));
        return new Position(line.Line, line.Character);
    }

    public static Protocol.Range ToRange(SourceText text, TextSpan span) => new(ToPosition(text, span.Start), ToPosition(text, span.End));

    public static Protocol.Range ToRange(LinePositionSpan span) =>
        new(new Position(span.Start.Line, span.Start.Character), new Position(span.End.Line, span.End.Character));

    public static TextSpan ToSpan(SourceText text, Protocol.Range range)
    {
        var start = ToOffset(text, range.Start);
        return TextSpan.FromBounds(start, Math.Max(start, ToOffset(text, range.End)));
    }
}
