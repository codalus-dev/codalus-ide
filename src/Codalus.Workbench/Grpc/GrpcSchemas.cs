using System.Collections.Concurrent;
using Codalus.Workbench.Localization;

namespace Codalus.Workbench.Grpc;

/// <summary>A project's <c>.proto</c> files, each with the folder its imports are relative to (<c>Grpc.Tools</c>' <c>ProtoRoot</c>).</summary>
public sealed record ProtoSource(string Project, IReadOnlyList<(string File, string Root)> Files);

/// <summary>A service, and the messages it uses.</summary>
public sealed record GrpcDescription(ProtoSchema Schema, ProtoService Service);

/// <summary>
/// The gRPC services that the solution's <c>.proto</c> files describe (M83, ADR 0167): the nearest project's first. Files
/// are compiled once, and again when one of them, or one they import, changes.
/// </summary>
public sealed class GrpcSchemas(Func<IReadOnlyList<ProtoSource>> sources, string? packages = null) : IDisposable
{
    private sealed record Compiled(string Stamp, ProtoCompilation Result, IReadOnlyList<string> Read);

    private readonly ConcurrentDictionary<string, Compiled> _compiled = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _compiling = new(1);

    /// <summary>Every schema of the solution, the one of the project that <paramref name="near"/> is in first; and what the compiler said of those it couldn't read.</summary>
    public async Task<(IReadOnlyList<(string Project, ProtoSchema Schema)> Schemas, IReadOnlyList<string> Errors)> AllAsync(string? near, CancellationToken cancellationToken)
    {
        var schemas = new List<(string, ProtoSchema)>();
        var errors = new List<string>();
        foreach (var source in sources().OrderByDescending(s => near is null ? 0 : Shared(Path.GetDirectoryName(s.Project)!, near)))
        {
            foreach (var root in source.Files.GroupBy(f => f.Root, StringComparer.Ordinal))
            {
                var result = await CompileAsync([.. root.Select(f => f.File).Order(StringComparer.Ordinal)], root.Key, cancellationToken).ConfigureAwait(false);
                if (result.Schema is { } schema)
                {
                    schemas.Add((source.Project, schema));
                }
                else if (result.Error is { } error)
                {
                    errors.Add(error);
                }
            }
        }

        return (schemas, [.. errors.Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>The description of a service, or null with what the compiler said of the files it couldn't read.</summary>
    public async Task<(GrpcDescription? Found, IReadOnlyList<string> Errors)> FindAsync(string? near, string service, CancellationToken cancellationToken)
    {
        var (schemas, errors) = await AllAsync(near, cancellationToken).ConfigureAwait(false);
        foreach (var (_, schema) in schemas)
        {
            if (schema.Services.TryGetValue(service, out var found))
            {
                return (new GrpcDescription(schema, found), errors);
            }
        }

        return (null, errors);
    }

    /// <summary>How much of a path a folder is: its length when the path is in it, else what they share, less than any folder it is in.</summary>
    private static int Shared(string folder, string path)
    {
        var prefix = folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? prefix.Length : 0;
    }

    private async Task<ProtoCompilation> CompileAsync(IReadOnlyList<string> files, string root, CancellationToken cancellationToken)
    {
        var key = root + "\n" + string.Join('\n', files);
        await _compiling.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_compiled.TryGetValue(key, out var known) && known.Stamp == Stamp(known.Read))
            {
                return known.Result;
            }

            var there = files.Where(File.Exists).ToList();
            if (there.Count == 0)
            {
                return new ProtoCompilation(null, null);
            }

            var result = await ProtoCompiler.CompileAsync(there, [root], packages, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<string> read = [.. files.Union((result.Schema?.Files ?? []).Select(f => Path.GetFullPath(Path.Combine(root, f))).Where(File.Exists), StringComparer.Ordinal)];
            if (result.Schema is not null)
            {
                // A failure can be over by the next time (the package restored, an import added), so it isn't kept.
                _compiled[key] = new Compiled(Stamp(read), result, read);
            }

            return result;
        }
        finally
        {
            _compiling.Release();
        }
    }

    public void Dispose() => _compiling.Dispose();

    private static string Stamp(IReadOnlyList<string> files) => string.Join('|', files.Select(f => File.GetLastWriteTimeUtc(f).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)));
}
