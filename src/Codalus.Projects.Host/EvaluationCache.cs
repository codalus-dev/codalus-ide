using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Codalus.Projects.Protocol;

namespace Codalus.Projects.Host;

/// <summary>
/// The persisted evaluations of a solution's projects (ADR 0147): each loaded project as MSBuild evaluated it last, for
/// one solution configuration, in the solution's state folder (<c>.codalus/state/&lt;solution&gt;/evaluation/&lt;configuration&gt;/</c>,
/// a file for each project; a project's <c>obj</c> folder isn't known before it is evaluated). A solution opened again
/// shows a project from its file when the build host, its SDK, the project's configuration and every file the
/// evaluation read (the project file, its imports, the assets file) are as they were, and then evaluates every project
/// anyway: what the files' dates can't say (a source file added or deleted outside the IDE, an environment variable, a
/// new <c>Directory.Build.props</c> above) is corrected a moment later. <c>CODALUS_EVALUATION_CACHE=0</c> turns it off.
/// No MSBuild types, so the tests compile it in.
/// </summary>
internal static class EvaluationCache
{
    /// <summary>Changes when what an entry holds, or what decides that it stands, changes: older entries are evaluated.</summary>
    public const int Schema = 1;

    public const string FolderName = "evaluation";

    public static bool Enabled => Environment.GetEnvironmentVariable("CODALUS_EVALUATION_CACHE") != "0";

    /// <summary>
    /// What entries were written by: this build host (a version reads only its own: the project model changes between
    /// versions) and the MSBuild it loaded (another SDK evaluates the same files differently).
    /// </summary>
    public static string Identity(string? msbuildPath) =>
        $"{typeof(EvaluationCache).Assembly.ManifestModule.ModuleVersionId:N}|{typeof(ProjectInfo).Assembly.ManifestModule.ModuleVersionId:N}|{msbuildPath}";

    /// <summary>The folder of a solution configuration's entries, in the solution's state folder.</summary>
    public static string Directory(string stateDirectory, string configuration)
    {
        var name = new StringBuilder(configuration.Length);
        foreach (var c in configuration)
        {
            name.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or ' ' ? c : '_');
        }

        // The name as it reads, and a hash of it as it is: "Debug|Any CPU" and "Debug_Any CPU" are two configurations.
        return Path.Combine(stateDirectory, FolderName, $"{name}-{Hash(configuration)[..8]}");
    }

    /// <summary>A project's entry: its name, to read the folder by, and a hash of its path, which two projects of one name don't share.</summary>
    public static string FileOf(string directory, string project) =>
        Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(project)}-{Hash(project)[..16]}.json");

    /// <summary>A file's size and date as a project's fingerprint and its entry hold them, or <c>missing</c>.</summary>
    public static string StampOf(FileInfo? file) => file is { Exists: true } ? $"{file.LastWriteTimeUtc.Ticks}:{file.Length}" : "missing";

    /// <summary>
    /// The project's entry, when it is this host's (<paramref name="identity"/>), for the same configuration, and no file
    /// the evaluation read has changed (each asked once through <paramref name="stamps"/>: every project imports the same
    /// SDK files); else null, and <paramref name="miss"/> says why.
    /// </summary>
    public static EvaluationCacheEntry? TryRead(string directory, string identity, string project, string configuration, string platform, StampMemo stamps, out string? miss)
    {
        EvaluationCacheEntry? entry;
        try
        {
            var file = FileOf(directory, project);
            entry = File.Exists(file) ? JsonSerializer.Deserialize(File.ReadAllBytes(file), EvaluationCacheJsonContext.Default.EvaluationCacheEntry) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            miss = "unreadable";
            return null;
        }

        if (entry is null)
        {
            miss = "no entry";
        }
        else if (entry.Schema != Schema || entry.Identity != identity)
        {
            miss = "another version or SDK";
        }
        else if (entry.Info is null || entry.Fingerprint is null || entry.Stamps is not { Length: > 0 } || entry.Imports is null
                 || !string.Equals(entry.Info.Path, project, StringComparison.Ordinal) || entry.Info.State != ProjectStates.Loaded)
        {
            miss = "unreadable";
        }
        else if (entry.Configuration != configuration || entry.Platform != platform)
        {
            miss = "another configuration";
        }
        else if (entry.Stamps.FirstOrDefault(s => stamps.Of(s.Path) != s.Stamp) is { } changed)
        {
            miss = "changed: " + changed.Path;
        }
        else
        {
            miss = null;
            return entry;
        }

        return null;
    }

    /// <summary>Writes a project's entry. False when the folder can't be written.</summary>
    public static bool Write(string directory, EvaluationCacheEntry entry)
    {
        try
        {
            var file = FileOf(directory, entry.Info!.Path);
            var temp = file + "." + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(entry, EvaluationCacheJsonContext.Default.EvaluationCacheEntry));
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // a cache that can't be written only costs the next open its evaluations
        }
    }

    /// <summary>Deletes a project's entry (it no longer loads, or wasn't read from the files as they are). False when it can't be.</summary>
    public static bool Delete(string directory, string project)
    {
        try
        {
            File.Delete(FileOf(directory, project));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes the entries of projects the solution no longer has (and what a stopped write left).</summary>
    public static void Prune(string directory, IEnumerable<string> projects)
    {
        try
        {
            var kept = projects.Select(p => FileOf(directory, p)).ToHashSet(StringComparer.Ordinal);
            foreach (var file in System.IO.Directory.EnumerateFiles(directory).Where(f => !kept.Contains(f)))
            {
                File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

/// <summary>Files' stamps (<see cref="EvaluationCache.StampOf"/>), each file asked once: the projects of a solution import the same SDK files.</summary>
internal sealed class StampMemo
{
    private readonly ConcurrentDictionary<string, string> _known = new(StringComparer.Ordinal);

    public string Of(string path) => _known.GetOrAdd(path, static p => EvaluationCache.StampOf(new FileInfo(p)));
}

/// <summary>A file an evaluation read, with its size and date then (<see cref="EvaluationCache.StampOf"/>).</summary>
internal sealed record FileStamp(string Path, string Stamp);

/// <summary>
/// A project's file in the evaluation cache: what its evaluation gave (the build host's <c>EvaluatedProject</c>), who
/// wrote it and for which configuration, and the files it read with their sizes and dates.
/// </summary>
internal sealed record EvaluationCacheEntry(
    int Schema,
    string? Identity,
    string? Configuration,
    string? Platform,
    ProjectInfo? Info,
    string[]? Imports,
    string? AssetsFile,
    DateTime AssetsStamp,
    string? Fingerprint,
    string? IntermediateDirectory,
    NetFrameworkRestore? NetFrameworkRestore,
    bool PerFramework,
    FileStamp[]? Stamps);

[JsonSerializable(typeof(EvaluationCacheEntry))]
[JsonSourceGenerationOptions(WriteIndented = false)]
internal sealed partial class EvaluationCacheJsonContext : JsonSerializerContext;
