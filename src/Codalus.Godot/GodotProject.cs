using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Codalus.Godot;

/// <summary>A node a script is attached to: the scene whose tree has it (the script's own scene, or one that instances it) and the node.</summary>
public sealed record GodotScriptAttachment(string ScenePath, GodotSceneNode Node);

/// <summary>A reference of a scene, resource or <c>project.godot</c> whose path names a file only in another case: a system that ignores case loads it, an exported game doesn't.</summary>
public sealed record GodotCaseMismatch(string ReferencedFrom, int Line, string Written, string OnDisk);

/// <summary>
/// A Godot game folder (one with <c>project.godot</c>) as Godot's file system sees it: its files by <c>res://</c> path
/// (case-sensitive, as an exported game's PCK; hidden folders and <c>.godot</c> left out, as the editor leaves them),
/// its settings, its text scenes and resources, and the uids of its files (their <c>.uid</c> and <c>.import</c> files and
/// the headers of text scenes and resources: <c>.godot/uid_cache.bin</c> is the editor's binary cache of the same). An
/// immutable snapshot, safe to read from any thread: <see cref="Update"/> makes the next one from the files that changed.
/// </summary>
public sealed class GodotProject
{
    public const string ProjectFileName = "project.godot";

    /// <summary>Text resources larger than this are read for their header (uid) only: meshes and animations saved as text can be large.</summary>
    private const int FullReadLimit = 4 * 1024 * 1024;

    private const int MaxEntries = 200_000;

    private readonly ImmutableHashSet<string> _files;
    private readonly ImmutableHashSet<string> _directories;
    private readonly ImmutableDictionary<string, GodotTextResource> _resources;
    private readonly ImmutableDictionary<string, string> _uidOfFile;
    private readonly Lazy<ImmutableDictionary<string, string>> _pathOfUid;
    private readonly Lazy<ILookup<string, string>> _byLowerPath;
    private readonly Lazy<ILookup<string, string>> _byLowerName;
    private readonly Lazy<ILookup<string, GodotScriptAttachment>> _attachments;
    private readonly ConcurrentDictionary<string, GodotSceneTree> _trees = new(StringComparer.Ordinal);

    private GodotProject(string root, GodotProjectSettings settings, ImmutableHashSet<string> files, ImmutableHashSet<string> directories,
        ImmutableDictionary<string, GodotTextResource> resources, ImmutableDictionary<string, string> uidOfFile, int version)
    {
        Root = root;
        Settings = settings;
        _files = files;
        _directories = directories;
        _resources = resources;
        _uidOfFile = uidOfFile;
        Version = version;
        _pathOfUid = new(() => _uidOfFile.GroupBy(p => p.Value, StringComparer.Ordinal).ToImmutableDictionary(g => g.Key, g => g.Select(p => p.Key).Order(StringComparer.Ordinal).First(), StringComparer.Ordinal));
        _byLowerPath = new(() => _files.Concat(_directories).ToLookup(p => p.ToLowerInvariant(), StringComparer.Ordinal));
        _byLowerName = new(() => _files.ToLookup(p => GodotPaths.FileName(p).ToLowerInvariant(), StringComparer.Ordinal));
        _attachments = new(IndexAttachments);
    }

    /// <summary>The game folder, a full path without a trailing separator.</summary>
    public string Root { get; }

    public GodotProjectSettings Settings { get; }

    /// <summary>Counts snapshots: each <see cref="Update"/> that changed something makes the next number.</summary>
    public int Version { get; }

    /// <summary>Every file's <c>res://</c> path.</summary>
    public IReadOnlyCollection<string> Files => _files;

    /// <summary>The text scenes (<c>.tscn</c>), by <c>res://</c> path.</summary>
    public IEnumerable<string> Scenes => _resources.Where(r => r.Value.Kind == GodotTextResourceKind.Scene).Select(r => r.Key).Order(StringComparer.Ordinal);

    /// <summary>The folder holding <c>project.godot</c> at or above <paramref name="directory"/>; null when there's none.</summary>
    public static string? FindRoot(string directory)
    {
        for (var folder = Path.GetFullPath(directory); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            if (File.Exists(Path.Combine(folder, ProjectFileName)))
            {
                return Path.TrimEndingDirectorySeparator(folder);
            }
        }

        return null;
    }

    /// <summary>Reads the game folder <paramref name="root"/> (which has <c>project.godot</c>).</summary>
    public static GodotProject Load(string root)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var files = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        var directories = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        Scan(root, root, files, directories);
        var resources = ImmutableDictionary.CreateBuilder<string, GodotTextResource>(StringComparer.Ordinal);
        var uids = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            Read(root, file, resources, uids);
        }

        return new GodotProject(root, ReadSettings(root), files.ToImmutable(), directories.ToImmutable(), resources.ToImmutable(), uids.ToImmutable(), 1);
    }

    /// <summary>
    /// The snapshot after the files at <paramref name="changedPaths"/> (full paths on disk) were created, changed,
    /// deleted or renamed (old and new path): those files are read again, a folder whole. This one when none of them is
    /// in the game.
    /// </summary>
    public GodotProject Update(IEnumerable<string> changedPaths)
    {
        var files = _files.ToBuilder();
        var directories = _directories.ToBuilder();
        var resources = _resources.ToBuilder();
        var uids = _uidOfFile.ToBuilder();
        var settings = Settings;
        var changed = false;
        foreach (var disk in changedPaths.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal))
        {
            if (GodotPaths.FromDisk(Root, disk) is not { } res || res == GodotPaths.ResPrefix || IsSkipped(res))
            {
                continue;
            }

            // What was there goes, file or folder, then what is there now comes back.
            var prefix = res + "/";
            bool Under(string path) => path == res || path.StartsWith(prefix, StringComparison.Ordinal);
            var before = files.Where(Under).Concat(directories.Where(Under)).ToHashSet(StringComparer.Ordinal);
            foreach (var gone in files.Where(Under).ToList())
            {
                files.Remove(gone);
                resources.Remove(gone);
                uids.Remove(gone);
                if (gone.EndsWith(".uid", StringComparison.Ordinal) || gone.EndsWith(".import", StringComparison.Ordinal))
                {
                    uids.Remove(gone[..gone.LastIndexOf('.')]);
                }
            }

            directories.ExceptWith([.. directories.Where(Under)]);
            if (Directory.Exists(disk))
            {
                directories.Add(res);
                var added = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
                Scan(Root, disk, added, directories);
                files.UnionWith(added);
                foreach (var file in added)
                {
                    Read(Root, file, resources, uids);
                }
            }
            else if (File.Exists(disk))
            {
                files.Add(res);
                Read(Root, res, resources, uids);

                // A file the companion describes: its uid comes back from the companion.
                foreach (var companion in new[] { res + ".uid", res + ".import" })
                {
                    if (files.Contains(companion))
                    {
                        Read(Root, companion, resources, uids);
                    }
                }
            }

            if (res == GodotPaths.ResPrefix + ProjectFileName)
            {
                settings = ReadSettings(Root);
            }

            // A file the index reads, or files and folders that came or went: a script or a texture saved again isn't a change.
            changed |= IsIndexed(res) || !before.SetEquals(files.Where(Under).Concat(directories.Where(Under)));
        }

        return changed ? new GodotProject(Root, settings, files.ToImmutable(), directories.ToImmutable(), resources.ToImmutable(), uids.ToImmutable(), Version + 1) : this;
    }

    /// <summary>Whether the index reads the file's text: settings, text scenes and resources, uid companions.</summary>
    private static bool IsIndexed(string res) =>
        res == GodotPaths.ResPrefix + ProjectFileName
        || res.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) || res.EndsWith(".tres", StringComparison.OrdinalIgnoreCase)
        || res.EndsWith(".uid", StringComparison.Ordinal) || res.EndsWith(".import", StringComparison.Ordinal);

    private static bool IsSkipped(string res)
    {
        // Hidden files and folders (.godot, .git, .vs) are not the game's, as the editor's file system has it.
        foreach (var part in res[GodotPaths.ResPrefix.Length..].Split('/'))
        {
            if (part.StartsWith('.'))
            {
                return true;
            }
        }

        return false;
    }

    private static GodotProjectSettings ReadSettings(string root)
    {
        try
        {
            return GodotProjectSettings.Parse(ReadShared(Path.Combine(root, ProjectFileName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return GodotProjectSettings.Parse(string.Empty);
        }
    }

    private static void Scan(string root, string folder, ImmutableHashSet<string>.Builder files, ImmutableHashSet<string>.Builder directories)
    {
        var pending = new Stack<string>();
        pending.Push(folder);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System, RecurseSubdirectories = false };
        while (pending.Count > 0 && files.Count + directories.Count < MaxEntries)
        {
            var current = pending.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(current, "*", options).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (Path.GetFileName(entry).StartsWith('.') || GodotPaths.FromDisk(root, entry) is not { } res)
                {
                    continue;
                }

                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    directories.Add(res);
                    if ((attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        pending.Push(entry);
                    }
                }
                else
                {
                    files.Add(res);
                }
            }
        }
    }

    /// <summary>Reads what the index keeps of a file: a text scene or resource, a uid from a companion file.</summary>
    private static void Read(string root, string res, ImmutableDictionary<string, GodotTextResource>.Builder resources, ImmutableDictionary<string, string>.Builder uids)
    {
        var disk = GodotPaths.ToDisk(root, res)!;
        try
        {
            if (res.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) || res.EndsWith(".tres", StringComparison.OrdinalIgnoreCase))
            {
                var length = new FileInfo(disk).Length;
                var resource = length > FullReadLimit ? GodotTextResource.ParseHeader(ReadStart(disk)) : GodotTextResource.Parse(ReadShared(disk));
                resources[res] = resource;
                if (GodotPaths.IsUid(resource.Uid))
                {
                    uids[res] = resource.Uid!;
                }
                else
                {
                    uids.Remove(res);
                }
            }
            else if (res.EndsWith(".uid", StringComparison.Ordinal))
            {
                SetUid(res[..^".uid".Length], GodotUids.FromUidFile(ReadShared(disk)));
            }
            else if (res.EndsWith(".import", StringComparison.Ordinal))
            {
                SetUid(res[..^".import".Length], GodotUids.FromImportFile(ReadShared(disk)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        void SetUid(string described, string? uid)
        {
            if (uid is not null)
            {
                uids[described] = uid;
            }
            else
            {
                uids.Remove(described);
            }
        }
    }

    private static string ReadStart(string path)
    {
        using var reader = new StreamReader(OpenShared(path));
        var buffer = new char[16 * 1024];
        var read = reader.ReadBlock(buffer, 0, buffer.Length);
        return new string(buffer, 0, read);
    }

    /// <summary>
    /// The game's files are read letting others write and delete them meanwhile: Godot's editor saves a scene while it's
    /// read here. <see cref="File.ReadAllText(string)"/> lets others only read, so on Windows a save in that moment
    /// failed with "being used by another process" (GodotChecksServiceTests' own save of a scene, PR #808's run
    /// 50252229755). A file read in the middle of a save is read again with the save's change.
    /// </summary>
    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static string ReadShared(string path)
    {
        using var reader = new StreamReader(OpenShared(path));
        return reader.ReadToEnd();
    }

    // ------------------------------------------------------------------ paths

    /// <summary>The <c>res://</c> path of a file on disk; null outside the game.</summary>
    public string? ToResPath(string diskPath) => GodotPaths.FromDisk(Root, Path.GetFullPath(diskPath));

    /// <summary>The file on disk a <c>res://</c> path names (whether it exists or not); null for another scheme.</summary>
    public string? ToDiskPath(string resPath) => GodotPaths.ToDisk(Root, resPath);

    /// <summary>Whether a <c>res://</c> path names a file or folder of the game, in exactly that case (a sub-resource's <c>::id</c> ignored).</summary>
    public bool Exists(string resPath)
    {
        var path = Normalize(resPath);
        return path == GodotPaths.ResPrefix || _files.Contains(path) || _directories.Contains(path);
    }

    /// <summary>The file or folder a <c>res://</c> path names only in another case (<c>res://Player.tscn</c> for <c>res://player.tscn</c>); null when there's none or it matches exactly.</summary>
    public string? InOtherCase(string resPath)
    {
        var path = Normalize(resPath);
        return Exists(path) ? null : _byLowerPath.Value[path.ToLowerInvariant()].Order(StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>The game's files named <paramref name="fileName"/>, ignoring case, by <c>res://</c> path.</summary>
    public IReadOnlyList<string> FilesNamed(string fileName) => [.. _byLowerName.Value[fileName.ToLowerInvariant()].Order(StringComparer.Ordinal)];

    private static string Normalize(string resPath) => GodotPaths.Simplify(GodotPaths.WithoutSubresource(resPath));

    // ------------------------------------------------------------------ uids and references

    /// <summary>The <c>res://</c> path of a <c>uid://</c>; null when no file of the game has it.</summary>
    public string? PathOfUid(string uid) => _pathOfUid.Value.GetValueOrDefault(uid);

    /// <summary>The uid of a file, from its <c>.uid</c> or <c>.import</c> file or its header.</summary>
    public string? UidOf(string resPath) => _uidOfFile.GetValueOrDefault(resPath);

    /// <summary>
    /// The file a reference names, as Godot resolves an <c>[ext_resource]</c>: its uid when a file has it, else its path,
    /// relative to <paramref name="fromResPath"/>'s folder when it isn't a <c>res://</c> path.
    /// </summary>
    public string? Resolve(string? uid, string? path, string? fromResPath = null)
    {
        if (GodotPaths.IsUid(uid) && PathOfUid(uid!) is { } byUid)
        {
            return byUid;
        }

        if (GodotPaths.IsUid(path))
        {
            return PathOfUid(path!);
        }

        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        if (!path.Contains("://", StringComparison.Ordinal) && fromResPath is not null)
        {
            return GodotPaths.Join(GodotPaths.BaseDirectory(fromResPath), path);
        }

        return path;
    }

    /// <summary>The text scene or resource at a <c>res://</c> path; null when there's none.</summary>
    public GodotTextResource? TextResource(string resPath) => _resources.GetValueOrDefault(resPath);

    /// <summary>
    /// The references whose path names a file only in another case: <c>[ext_resource]</c> paths (when no uid names the
    /// file instead), the main scene and autoloads.
    /// </summary>
    public IReadOnlyList<GodotCaseMismatch> CaseMismatches()
    {
        var found = new List<GodotCaseMismatch>();
        foreach (var (path, resource) in _resources.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            foreach (var ext in resource.ExtResources)
            {
                if (GodotPaths.IsUid(ext.Uid) && PathOfUid(ext.Uid!) is not null)
                {
                    continue;
                }

                if (Resolve(null, ext.Path, path) is { } target && GodotPaths.IsResPath(target) && InOtherCase(target) is { } onDisk)
                {
                    found.Add(new GodotCaseMismatch(path, ext.Line, target, onDisk));
                }
            }
        }

        var project = GodotPaths.ResPrefix + ProjectFileName;
        if (Settings.File.Find("application", "run/main_scene") is { Value: var main } entry && main.AsString is { } scene && GodotPaths.IsResPath(scene) && InOtherCase(scene) is { } mainOnDisk)
        {
            found.Add(new GodotCaseMismatch(project, entry.Line, scene, mainOnDisk));
        }

        foreach (var autoload in Settings.Autoloads)
        {
            if (GodotPaths.IsResPath(autoload.Path) && InOtherCase(autoload.Path) is { } onDisk)
            {
                found.Add(new GodotCaseMismatch(project, autoload.Line, autoload.Path, onDisk));
            }
        }

        return found;
    }

    // ------------------------------------------------------------------ scenes, scripts, autoloads, input

    /// <summary>A scene's tree with what it instances (made once per snapshot).</summary>
    public GodotSceneTree SceneTree(string scenePath) =>
        _trees.GetOrAdd(scenePath, path => GodotSceneTree.Compose(path, TextResource, (from, ext) => Resolve(ext.Uid, ext.Path, from)));

    /// <summary>The nodes a script (<c>res://</c> path) is attached to, in every scene's tree: its own scenes' and those that instance them.</summary>
    public IReadOnlyList<GodotScriptAttachment> Attachments(string scriptPath) => [.. _attachments.Value[scriptPath]];

    /// <summary>Every script attached to a node of some scene, by <c>res://</c> path.</summary>
    public IEnumerable<string> AttachedScripts => _attachments.Value.Select(g => g.Key).Order(StringComparer.Ordinal);

    private ILookup<string, GodotScriptAttachment> IndexAttachments() =>
        Scenes.SelectMany(scene => SceneTree(scene).Nodes.Where(n => n.Script is not null).Select(n => new GodotScriptAttachment(scene, n)))
            .ToLookup(a => a.Node.Script!, StringComparer.Ordinal);

    /// <summary>The autoloads, with the <c>res://</c> path each loads (through its uid when it names one).</summary>
    public IReadOnlyList<(GodotAutoload Autoload, string? Path)> Autoloads =>
        [.. Settings.Autoloads.Select(a => (a, Resolve(null, a.Path)))];

    /// <summary>Whether an input action exists: declared in <c>[input]</c>, or one of Godot's built-in <c>ui_*</c> actions.</summary>
    public bool HasInputAction(string action) =>
        GodotInputMap.BuiltInActions.Contains(action) || Settings.File.Find("input", action) is not null;
}
