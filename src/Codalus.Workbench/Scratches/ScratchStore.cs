using System.Text.Json;

namespace Codalus.Workbench.Scratches;

/// <summary>What a scratch file is, from its extension: whether it runs, and how (M85, ADR 0145).</summary>
public enum ScratchKind
{
    /// <summary>Edited only (JSON, XML, Markdown and every other language).</summary>
    Text,

    /// <summary>A C# file-based app: <c>dotnet run</c> runs it, and it debugs (<c>#:package</c>, <c>#:sdk</c>).</summary>
    CSharp,

    /// <summary>A query on a Database Explorer connection, as the query editor runs one.</summary>
    Sql,

    /// <summary>Requests sent as an <c>.http</c> file's are.</summary>
    Http,
}

/// <summary>A scratch file: its path in the scratches folder, its name there, and its kind.</summary>
public sealed record ScratchFile(string Path, string Name, ScratchKind Kind, DateTime Modified);

/// <summary>
/// The user's scratch files (M85, ADR 0145, D78): a folder of their own in the user data folder, outside every solution
/// and its source control, the same for every solution and with none open. Each scratch is a file named for its
/// language's extension (<c>scratch.cs</c>, <c>scratch_1.json</c>); what each SQL scratch runs on is kept beside them,
/// in <c>.scratches.json</c>.
/// </summary>
public sealed class ScratchStore
{
    /// <summary>The file that keeps what the scratches need between sessions (a SQL scratch's connection).</summary>
    public const string StateFileName = ".scratches.json";

    /// <summary>
    /// The MSBuild files the folder has so that a C# scratch builds the same wherever the user data folder is: MSBuild
    /// imports the nearest of each from the folders above, and a user data folder inside a repository (a development
    /// build's <c>--user-data-dir .work/user-data</c>) gave the scratches its central package management (NU1008 on every
    /// <c>#:package</c>). Empty ones here stop the search. They aren't scratches.
    /// </summary>
    public static readonly IReadOnlyList<string> IsolationFiles = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];

    private readonly object _gate = new();
    private Dictionary<string, (string Connection, string? Database)>? _connections;

    public ScratchStore(string folder)
    {
        Folder = Path.GetFullPath(folder);
    }

    /// <summary>The scratches folder: <c>scratches</c> in the user data folder.</summary>
    public string Folder { get; }

    /// <summary>A scratch was made, renamed or deleted here (not by another program: the list is read again when it's shown).</summary>
    public event EventHandler? Changed;

    /// <summary>The kind of a scratch, from its extension.</summary>
    public static ScratchKind KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cs" => ScratchKind.CSharp,
        ".sql" => ScratchKind.Sql,
        ".http" or ".rest" => ScratchKind.Http,
        _ => ScratchKind.Text,
    };

    /// <summary>Whether <paramref name="path"/> is a file in the scratches folder (not in a folder below it).</summary>
    public bool Contains(string? path) =>
        path is not null && Path.IsPathFullyQualified(path)
        && string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Folder, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
        && !Path.GetFileName(path).StartsWith('.') && !IsolationFiles.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates the folder, with its <see cref="IsolationFiles"/>, if they aren't there.</summary>
    public void EnsureFolder()
    {
        Directory.CreateDirectory(Folder);
        foreach (var name in IsolationFiles)
        {
            var file = Path.Combine(Folder, name);
            if (!File.Exists(file))
            {
                File.WriteAllText(file, "<!-- Codalus IDE's scratches: stops MSBuild from importing this file from the folders above. -->\n<Project />\n");
            }
        }
    }

    /// <summary>The scratches, newest first; none when the folder isn't there yet.</summary>
    public IReadOnlyList<ScratchFile> List()
    {
        try
        {
            if (!Directory.Exists(Folder))
            {
                return [];
            }

            return [.. new DirectoryInfo(Folder).EnumerateFiles()
                .Where(f => !f.Name.StartsWith('.') && (f.Attributes & FileAttributes.Hidden) == 0 && !IsolationFiles.Contains(f.Name, StringComparer.OrdinalIgnoreCase))
                .Select(f => new ScratchFile(f.FullName, f.Name, KindOf(f.Name), f.LastWriteTimeUtc))
                .OrderByDescending(f => f.Modified)
                .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// A new scratch with <paramref name="extension"/> (<c>.cs</c>) and <paramref name="content"/>: <c>scratch.cs</c>, or
    /// the first of <c>scratch_1.cs</c>, <c>scratch_2.cs</c>… that isn't taken.
    /// </summary>
    public ScratchFile Create(string extension, string content)
    {
        if (!extension.StartsWith('.'))
        {
            extension = "." + extension;
        }

        EnsureFolder();
        for (var i = 0; ; i++)
        {
            var name = (i == 0 ? "scratch" : $"scratch_{i}") + extension;
            var path = Path.Combine(Folder, name);
            try
            {
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(content);
                }

                Changed?.Invoke(this, EventArgs.Empty);
                return new ScratchFile(path, name, KindOf(name), File.GetLastWriteTimeUtc(path));
            }
            catch (IOException) when (File.Exists(path))
            {
                // Taken: the next number.
            }
        }
    }

    /// <summary>
    /// Renames a scratch to <paramref name="newName"/> in the same folder. Throws <see cref="ArgumentException"/> for a
    /// name that isn't a plain file name and <see cref="IOException"/> when another scratch has it.
    /// </summary>
    public string Rename(string path, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || newName != Path.GetFileName(newName) || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName.StartsWith('.')
            || IsolationFiles.Contains(newName, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"'{newName}' isn't a file name.", nameof(newName));
        }

        var target = Path.Combine(Folder, newName);
        if (string.Equals(target, path, StringComparison.Ordinal))
        {
            return target;
        }

        // A change of case only, on a file system that ignores case, is a rename too.
        var sameFile = string.Equals(target, path, StringComparison.OrdinalIgnoreCase);
        if (File.Exists(target) && !sameFile)
        {
            throw new IOException($"A scratch named '{newName}' already exists.");
        }

        File.Move(path, target);
        lock (_gate)
        {
            var connections = Connections();
            if (connections.Remove(Path.GetFileName(path), out var connection))
            {
                connections[newName] = connection;
                SaveConnections(connections);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return target;
    }

    /// <summary>Deletes a scratch (and what's kept for it).</summary>
    public void Delete(string path)
    {
        File.Delete(path);
        lock (_gate)
        {
            var connections = Connections();
            if (connections.Remove(Path.GetFileName(path)))
            {
                SaveConnections(connections);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The connection (and database) a SQL scratch last ran on, if it's kept.</summary>
    public (string Connection, string? Database)? ConnectionOf(string path)
    {
        lock (_gate)
        {
            return Connections().TryGetValue(Path.GetFileName(path), out var connection) ? connection : null;
        }
    }

    /// <summary>Keeps the connection a SQL scratch runs on, for the next session; null forgets it.</summary>
    public void SetConnection(string path, string? connection, string? database)
    {
        lock (_gate)
        {
            var connections = Connections();
            var name = Path.GetFileName(path);
            if (connection is null ? !connections.Remove(name) : connections.TryGetValue(name, out var kept) && kept == (connection, database))
            {
                return;
            }

            if (connection is not null)
            {
                connections[name] = (connection, database);
            }

            SaveConnections(connections);
        }
    }

    private Dictionary<string, (string Connection, string? Database)> Connections()
    {
        if (_connections is not null)
        {
            return _connections;
        }

        _connections = new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
        try
        {
            var file = Path.Combine(Folder, StateFileName);
            if (File.Exists(file))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                if (document.RootElement.TryGetProperty("connections", out var list) && list.ValueKind == JsonValueKind.Object)
                {
                    foreach (var entry in list.EnumerateObject())
                    {
                        if (entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                        {
                            var database = entry.Value.TryGetProperty("database", out var db) && db.ValueKind == JsonValueKind.String ? db.GetString() : null;
                            _connections[entry.Name] = (id.GetString()!, database);
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable: the scratches run on no connection until one is chosen again.
        }

        return _connections;
    }

    private void SaveConnections(Dictionary<string, (string Connection, string? Database)> connections)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteStartObject("connections");
                foreach (var (name, (id, database)) in connections.OrderBy(c => c.Key, StringComparer.Ordinal))
                {
                    writer.WriteStartObject(name);
                    writer.WriteString("id", id);
                    if (database is not null)
                    {
                        writer.WriteString("database", database);
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            File.WriteAllBytes(Path.Combine(Folder, StateFileName), stream.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not kept: chosen again next session.
        }
    }
}
