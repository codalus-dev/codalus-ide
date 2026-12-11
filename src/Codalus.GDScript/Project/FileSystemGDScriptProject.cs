using System.Text.RegularExpressions;

namespace Codalus.GDScript;

/// <summary>
/// A Godot project on disk: <c>res://</c> is the folder that holds <c>project.godot</c>. Unsaved editor buffers override
/// the files (<see cref="SetOverlay"/>). Global classes are found by scanning the project's scripts as Godot's editor
/// file system does, autoloads are read from <c>project.godot</c>, and a resource's type from its <c>.import</c> file or
/// its extension. Call <see cref="Refresh"/> after files change on disk. Not thread-safe.
/// </summary>
public sealed partial class FileSystemGDScriptProject : IGDScriptProject
{
    private readonly Dictionary<string, string> _overlays = new(StringComparer.Ordinal);
    private Dictionary<string, GlobalScriptClass>? _globalClasses;
    private List<AutoloadInfo>? _autoloads;

    /// <summary>Opens the project in <paramref name="rootFolder"/> (the folder of <c>project.godot</c>).</summary>
    public FileSystemGDScriptProject(string rootFolder)
    {
        RootFolder = Path.GetFullPath(rootFolder);
    }

    /// <summary>The project's folder.</summary>
    public string RootFolder { get; }

    /// <summary>A <c>res://</c> path's file on disk.</summary>
    public string ToFileSystemPath(string resPath)
    {
        ArgumentNullException.ThrowIfNull(resPath);
        var relative = resPath.StartsWith("res://", StringComparison.Ordinal) ? resPath["res://".Length..] : resPath;
        return Path.GetFullPath(Path.Combine(RootFolder, relative.Replace('/', Path.DirectorySeparatorChar)));
    }

    /// <summary>A file's <c>res://</c> path, or null when it's outside the project.</summary>
    public string? ToResPath(string fileSystemPath)
    {
        var full = Path.GetFullPath(fileSystemPath);
        var relative = Path.GetRelativePath(RootFolder, full);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return null;
        }
        return "res://" + relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>Uses <paramref name="source"/> for a script instead of its file (an editor's unsaved text); null removes it.</summary>
    public void SetOverlay(string resPath, string? source)
    {
        if (source == null)
        {
            _overlays.Remove(resPath);
        }
        else
        {
            _overlays[resPath] = source;
        }
        if (resPath.EndsWith(".gd", StringComparison.Ordinal))
        {
            _globalClasses = null;
        }
    }

    /// <summary>Forgets what was read from disk (global classes, autoloads), to read it again.</summary>
    public void Refresh()
    {
        _globalClasses = null;
        _autoloads = null;
    }

    /// <inheritdoc/>
    public bool FileExists(string path) => _overlays.ContainsKey(path) || File.Exists(ToFileSystemPath(path));

    /// <inheritdoc/>
    public string? ReadSourceCode(string path)
    {
        if (_overlays.TryGetValue(path, out var source))
        {
            return source;
        }
        try
        {
            var file = ToFileSystemPath(path);
            return File.Exists(file) ? File.ReadAllText(file) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public string GetResourceType(string path)
    {
        if (!FileExists(path))
        {
            return "";
        }
        var import = ToFileSystemPath(path) + ".import";
        if (File.Exists(import))
        {
            try
            {
                var match = ImportTypeRegex().Match(File.ReadAllText(import));
                if (match.Success)
                {
                    return match.Groups[1].Value;
                }
            }
            catch (IOException)
            {
            }
        }
        return ResourceTypes.FromExtension(path);
    }

    /// <inheritdoc/>
    public GlobalScriptClass? FindGlobalClass(string name) => GetGlobalClasses().GetValueOrDefault(name);

    /// <inheritdoc/>
    public IEnumerable<GlobalScriptClass> GlobalClasses => GetGlobalClasses().Values;

    /// <inheritdoc/>
    public AutoloadInfo? FindAutoload(string name) => GetAutoloads().Find(a => a.Name == name);

    /// <inheritdoc/>
    public IEnumerable<AutoloadInfo> Autoloads => GetAutoloads();

    /// <inheritdoc/>
    public string? GetSceneRootScript(string scenePath)
    {
        var text = ReadSourceCode(scenePath);
        if (text == null)
        {
            return null;
        }
        // The root node is the first [node] without a parent; its script is an [ext_resource] of type Script.
        var root = RootNodeRegex().Match(text);
        if (!root.Success)
        {
            return null;
        }
        var script = NodeScriptRegex().Match(text, root.Index);
        var nextNode = text.IndexOf("\n[", root.Index + 1, StringComparison.Ordinal);
        if (!script.Success || (nextNode >= 0 && script.Index > nextNode))
        {
            return null;
        }
        foreach (Match resource in ExtResourceRegex().Matches(text))
        {
            if (resource.Groups["id"].Value == script.Groups[1].Value)
            {
                return resource.Groups["path"].Value;
            }
        }
        return null;
    }

    private Dictionary<string, GlobalScriptClass> GetGlobalClasses()
    {
        if (_globalClasses != null)
        {
            return _globalClasses;
        }
        var classes = new Dictionary<string, GlobalScriptClass>(StringComparer.Ordinal);
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in EnumerateScripts(RootFolder))
        {
            if (ToResPath(file) is { } resPath)
            {
                paths.Add(resPath);
            }
        }
        foreach (var overlay in _overlays.Keys.Where(p => p.EndsWith(".gd", StringComparison.Ordinal)))
        {
            paths.Add(overlay);
        }
        foreach (var path in paths)
        {
            var found = GlobalClassScanner.Scan(path, ReadSourceCode);
            if (found != null)
            {
                classes.TryAdd(found.Name, found);
            }
        }
        _globalClasses = classes;
        return classes;
    }

    private static IEnumerable<string> EnumerateScripts(string folder)
    {
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            string[] files, folders;
            try
            {
                files = Directory.GetFiles(current, "*.gd");
                folders = Directory.GetDirectories(current);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var file in files)
            {
                yield return file;
            }
            foreach (var sub in folders)
            {
                var name = Path.GetFileName(sub);
                // Godot skips hidden folders (.godot, .git) and folders holding a .gdignore file.
                if (name.StartsWith('.') || File.Exists(Path.Combine(sub, ".gdignore")))
                {
                    continue;
                }
                pending.Push(sub);
            }
        }
    }

    private List<AutoloadInfo> GetAutoloads()
    {
        if (_autoloads != null)
        {
            return _autoloads;
        }
        var autoloads = new List<AutoloadInfo>();
        var projectFile = Path.Combine(RootFolder, "project.godot");
        if (File.Exists(projectFile))
        {
            try
            {
                autoloads.AddRange(ParseAutoloads(File.ReadAllText(projectFile)));
            }
            catch (IOException)
            {
            }
        }
        _autoloads = autoloads;
        return autoloads;
    }

    /// <summary>The <c>[autoload]</c> section of a <c>project.godot</c> file.</summary>
    public static IEnumerable<AutoloadInfo> ParseAutoloads(string projectGodot)
    {
        ArgumentNullException.ThrowIfNull(projectGodot);
        var inAutoload = false;
        foreach (var rawLine in projectGodot.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith('['))
            {
                inAutoload = line == "[autoload]";
                continue;
            }
            if (!inAutoload || line.Length == 0 || line.StartsWith(';'))
            {
                continue;
            }
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                continue;
            }
            var name = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value[1..^1];
            }
            var isSingleton = value.StartsWith('*');
            if (isSingleton)
            {
                value = value[1..];
            }
            yield return new AutoloadInfo(name, value, isSingleton);
        }
    }

    [GeneratedRegex("^type=\"([^\"]+)\"", RegexOptions.Multiline)]
    private static partial Regex ImportTypeRegex();

    [GeneratedRegex("^\\[node [^\\]]*\\]", RegexOptions.Multiline)]
    private static partial Regex RootNodeRegex();

    [GeneratedRegex("^script = ExtResource\\(\"?([^\")]+)\"?\\)", RegexOptions.Multiline)]
    private static partial Regex NodeScriptRegex();

    [GeneratedRegex("^\\[ext_resource [^\\]]*path=\"(?<path>[^\"]+)\"[^\\]]*id=\"?(?<id>[^\"\\] ]+)\"?", RegexOptions.Multiline)]
    private static partial Regex ExtResourceRegex();
}
