using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Codalus.LanguageServices.Host;

/// <summary>
/// Loads analyzer and source generator assemblies, one <see cref="AssemblyLoadContext"/> per directory (a package's
/// analyzer folder, or a project's output), so different versions of the same dependency can coexist. Assemblies the
/// host already has (Roslyn, the runtime) come from the default context. Files are loaded from memory, so analyzers
/// built by projects in the solution stay writable for the next build. After such a build, its directory gets a new
/// context (#943): an assembly can't be loaded again into the one that has it.
/// </summary>
/// <remarks>
/// An analyzer's dependency is found next to it, else among the analyzers the projects name
/// (<see cref="AddDependencyLocation"/>, as the compiler resolves them), loaded by its own directory's context so every
/// analyzer that uses it sees one assembly: Windows Forms' C# generator (<c>analyzers/dotnet/cs</c>) uses
/// <c>System.Windows.Forms.Analyzers</c> one folder up (<c>analyzers/dotnet</c>), and without it the generator failed
/// and <c>ApplicationConfiguration</c> was never generated.
/// <para>
/// A replaced context isn't unloaded: solutions of before the build may still run its generators, and collectible
/// contexts don't take every assembly. A rebuilt generator costs its size in memory until the host ends.
/// </para>
/// </remarks>
internal sealed class AnalyzerLoader : IAnalyzerAssemblyLoader
{
    private static readonly HashSet<string> s_hostAssemblies = new(
        ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>(),
        StringComparer.OrdinalIgnoreCase);

    private readonly Lock _contextsGate = new();
    private readonly Dictionary<string, DirectoryContext> _contexts = new(Paths.Comparer);

    /// <summary>The analyzer files the projects name, by assembly name: where a dependency not next to its analyzer is.</summary>
    private readonly ConcurrentDictionary<string, string> _dependencies = new(StringComparer.OrdinalIgnoreCase);

    public void AddDependencyLocation(string fullPath)
    {
        if (Path.GetFileNameWithoutExtension(fullPath) is { Length: > 0 } name)
        {
            _dependencies.TryAdd(name, fullPath);
        }
    }

    /// <summary>
    /// Whether what is loaded from <paramref name="fullPath"/>'s directory is still what's on disk, with the
    /// dependencies it took from other directories (true when nothing is loaded from it yet).
    /// </summary>
    public bool IsCurrent(string fullPath)
    {
        DirectoryContext? context;
        lock (_contextsGate)
        {
            context = _contexts.GetValueOrDefault(Path.GetDirectoryName(fullPath) ?? string.Empty);
        }

        return context?.IsCurrent([]) ?? true;
    }

    public Assembly LoadFromPath(string fullPath) => Context(Path.GetDirectoryName(fullPath) ?? string.Empty).LoadFile(fullPath);

    private DirectoryContext Context(string directory)
    {
        lock (_contextsGate)
        {
            if (!_contexts.TryGetValue(directory, out var context) || !context.IsCurrent([]))
            {
                _contexts[directory] = context = new DirectoryContext(this, directory);
            }

            return context;
        }
    }

    private sealed class DirectoryContext(AnalyzerLoader loader, string directory) : AssemblyLoadContext("analyzers: " + directory)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, Assembly> _loaded = new(Paths.Comparer);

        // What this context read, or looked for and didn't find, as it was then; and the contexts its dependencies came from.
        // Concurrent, not under _gate: a check takes no context's lock, so two contexts can't wait for each other.
        private readonly ConcurrentDictionary<string, FileStamp> _files = new(Paths.Comparer);
        private readonly ConcurrentDictionary<DirectoryContext, bool> _uses = new();

        public bool IsCurrent(HashSet<DirectoryContext> seen) =>
            !seen.Add(this) || (_files.All(f => FileStamp.Of(f.Key) == f.Value) && _uses.Keys.All(c => c.IsCurrent(seen)));

        public Assembly LoadFile(string path)
        {
            lock (_gate)
            {
                if (_loaded.TryGetValue(path, out var existing))
                {
                    return existing;
                }

                _files[path] = FileStamp.Of(path); // before it's read: one rewritten meanwhile is seen as changed

                // Shared with writers: a build that replaces the file meanwhile isn't refused (Windows).
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var assembly = LoadFromStream(stream);
                _loaded[path] = assembly;
                return assembly;
            }
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is not { } name || s_hostAssemblies.Contains(name))
            {
                return null; // the default context (Roslyn, System.*)
            }

            var candidate = Path.Combine(directory, name + ".dll");
            if (File.Exists(candidate))
            {
                return LoadFile(candidate);
            }

            // Another analyzer of the projects, in its own directory's context (the same assembly its other users get).
            _files.TryAdd(candidate, default);
            if (!loader._dependencies.TryGetValue(name, out var elsewhere) || !File.Exists(elsewhere))
            {
                return null;
            }

            var other = loader.Context(Path.GetDirectoryName(elsewhere) ?? string.Empty);
            _uses.TryAdd(other, true);
            return other.LoadFile(elsewhere);
        }
    }
}
