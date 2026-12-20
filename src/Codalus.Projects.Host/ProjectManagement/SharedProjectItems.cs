using Codalus.Projects.Protocol;
using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;

namespace Codalus.Projects.Host.ProjectManagement;

/// <summary>The item edits of a project, whichever file holds its items (<see cref="ProjectItems"/>, <see cref="SharedProjectItems"/>).</summary>
internal interface IProjectItemEdits
{
    void Set(string file, string? itemType, IReadOnlyDictionary<string, string?>? metadata);

    void Exclude(string path);

    void IncludeInProject(string path);

    void Move(string file, string target, bool after);

    void AddLinks(IEnumerable<string> files, string folder);

    void AddFolder(string folder);

    void Arrived(string path);

    void Receive(string root, IEnumerable<ProjectItems.CarriedItem> items);
}

/// <summary>
/// Item edits of a shared project (<see cref="SharedProject"/>): its items are in its <c>.projitems</c> file, each
/// written out (no globs) with <c>$(MSBuildThisFileDirectory)</c> before its path, as the classic IDE writes them. The
/// file is edited through MSBuild's construction model with its formatting kept, and never evaluated. Only
/// unconditioned items in top-level item groups are edited.
/// </summary>
internal sealed class SharedProjectItems : IProjectItemEdits, IDisposable
{
    private static readonly StringComparison s_pathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Build actions a shared project's file can have.</summary>
    private static readonly string[] s_itemTypes = ["None", "Compile", "Content", "EmbeddedResource", "AdditionalFiles", "Page", "ApplicationDefinition", "Resource", "AvaloniaResource", "AvaloniaXaml"];

    /// <summary>Folders never included (version control, IDE state, packages, build output).</summary>
    private static readonly HashSet<string> s_skippedFolders = new(StringComparer.OrdinalIgnoreCase) { ".git", ".vs", ".idea", "node_modules", "bin", "obj", ".godot" };

    private readonly StringCacheGate.Scope _gate;
    private readonly ProjectCollection _collection = new();
    private readonly string _projectDirectory;
    private readonly string _directory;
    private readonly string _before;

    private SharedProjectItems(string project, string itemsFile, StringCacheGate.Scope gate)
    {
        _gate = gate;
        Project = project;
        Path = itemsFile;
        _projectDirectory = System.IO.Path.GetDirectoryName(project)!;
        _directory = System.IO.Path.GetDirectoryName(itemsFile)!;
        Xml = ProjectRootElement.Open(itemsFile, _collection, preserveFormatting: true);
        Xml.Reload(throwIfUnsavedChanges: false, preserveFormatting: true); // always the file on disk
        _before = Xml.RawXml;
    }

    /// <summary>The shared project (<c>.shproj</c>).</summary>
    public string Project { get; }

    /// <summary>The file that holds its items (<c>.projitems</c>): the one the edits change.</summary>
    public string Path { get; }

    public ProjectRootElement Xml { get; }

    public bool Changed => Xml.RawXml != _before;

    /// <summary>Opens the items file of the shared project <paramref name="project"/> for edits.</summary>
    /// <remarks>It holds <see cref="StringCacheGate"/> until disposed, as <see cref="ProjectItems"/> does.</remarks>
    /// <exception cref="InvalidOperationException">The project imports no <c>.projitems</c> file, or the file is gone.</exception>
    public static SharedProjectItems Open(string project)
    {
        if (SharedProject.ItemsFile(project) is not { } itemsFile || !File.Exists(itemsFile))
        {
            throw new InvalidOperationException($"{System.IO.Path.GetFileName(project)} has no .projitems file to list its files in.");
        }

        var gate = StringCacheGate.Enter();
        try
        {
            return new(project, itemsFile, gate);
        }
        catch
        {
            gate.Dispose();
            throw;
        }
    }

    /// <summary>Writes the items file if an edit changed it. Returns whether it did.</summary>
    public bool Save()
    {
        if (!Changed)
        {
            return false;
        }

        Xml.SaveFile();
        return true;
    }

    public void Dispose()
    {
        _collection.Dispose();
        _gate.Dispose();
    }

    // ------------------------------------------------------------------ reading

    /// <summary>The file as the Properties window shows it.</summary>
    public ItemInfoResult Describe(string file)
    {
        file = Normalize(file);
        var elements = FileElements(file).ToList();
        var primary = elements.FirstOrDefault();
        var metadata = new List<ItemMetadataInfo>();
        if (primary is not null)
        {
            var names = new List<string>(ProjectItems.WellKnownMetadata);
            names.AddRange(primary.Metadata.Select(m => m.Name).Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)));
            foreach (var name in names)
            {
                var value = primary.Metadata.LastOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
                metadata.Add(new ItemMetadataInfo(name, value ?? string.Empty, value));
            }
        }

        var link = primary?.Metadata.LastOrDefault(m => m.Name.Equals(ItemMetadataNames.Link, StringComparison.OrdinalIgnoreCase))?.Value;
        return new ItemInfoResult(
            Path,
            file,
            primary?.ItemType,
            primary is not null && (!IsUnder(file, _projectDirectory) || !string.IsNullOrEmpty(link)),
            string.IsNullOrEmpty(link) ? null : link,
            false,
            [.. elements.Select(e => new ItemElementInfo(ItemOperations.Include, e.ItemType, e.Include, e.Location.Line, null))],
            [.. metadata],
            [.. s_itemTypes.Union(elements.Select(e => e.ItemType), StringComparer.OrdinalIgnoreCase)]);
    }

    // ------------------------------------------------------------------ build action and metadata

    /// <summary>
    /// Gives the file the item type <paramref name="itemType"/> (null: keep it) and the metadata (null value: none). A
    /// file that isn't an item yet is included first.
    /// </summary>
    public void Set(string file, string? itemType, IReadOnlyDictionary<string, string?>? metadata)
    {
        file = Normalize(file);
        var element = FileElements(file).FirstOrDefault();
        var type = itemType is { Length: > 0 } ? itemType : element?.ItemType
                   ?? throw new InvalidOperationException($"{System.IO.Path.GetFileName(file)} is not an item of {System.IO.Path.GetFileName(Project)}.");
        if (element is null)
        {
            element = Add(type, Value(file));
        }
        else if (!element.ItemType.Equals(type, StringComparison.OrdinalIgnoreCase))
        {
            // The item with its metadata, as the new type, among that type's items.
            var carried = element.Metadata.Select(m => (m.Name, m.Value, m.ExpressedAsAttribute)).ToList();
            var include = element.Include;
            Remove(element);
            element = Add(type, include);
            foreach (var (name, value, asAttribute) in carried)
            {
                element.AddMetadata(name, value, asAttribute);
            }
        }

        foreach (var (name, value) in metadata ?? new Dictionary<string, string?>())
        {
            var existing = element.Metadata.Where(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (string.IsNullOrEmpty(value))
            {
                foreach (var definition in existing)
                {
                    element.RemoveChild(definition);
                }
            }
            else if (existing.Count > 0)
            {
                existing[^1].Value = value;
            }
            else
            {
                element.AddMetadata(name, value, expressAsAttribute: false);
            }
        }
    }

    // ------------------------------------------------------------------ include and exclude

    /// <summary>Exclude From Project: the file (or every file under the folder, and the folder's own item) stops being an item.</summary>
    public void Exclude(string path)
    {
        path = Normalize(path);
        foreach (var element in Items().Where(e => SharedProject.FullPath(_directory, e.Include) is { } full && IsSameOrUnder(full, path)).ToList())
        {
            Remove(element);
        }
    }

    /// <summary>Include In Project: the file (or every file under the folder) becomes an item, with the type its extension gives it.</summary>
    public void IncludeInProject(string path)
    {
        path = Normalize(path);
        foreach (var file in Directory.Exists(path) ? [.. FilesUnder(path)] : new List<string> { path })
        {
            if (!IsProjectFile(file) && !FileElements(file).Any())
            {
                Add(DefaultItemType(file), Value(file));
            }
        }

        RemoveFolderItemsAbove(path);
    }

    /// <summary>
    /// New Folder: a <c>Folder</c> item for a folder of the project that holds no item, so the project shows it, as the
    /// classic IDE writes it (<c>&lt;Folder Include="$(MSBuildThisFileDirectory)Models\" /&gt;</c>).
    /// </summary>
    public void AddFolder(string folder)
    {
        folder = Normalize(folder);
        if (!IsUnder(folder, _directory) || Items().Any(e => SharedProject.FullPath(_directory, e.Include) is { } full && IsSameOrUnder(full, folder)))
        {
            return;
        }

        Add("Folder", Value(folder) + "\\");
    }

    /// <summary>
    /// A file or folder arrived in the project's folder (created, added, moved or copied in). A shared project lists
    /// every file, so what arrived is included; a folder with no file in it gets a <c>Folder</c> item
    /// (<see cref="AddFolder"/>), and the <c>Folder</c> items of the folders it is in go.
    /// </summary>
    public void Arrived(string path)
    {
        path = Normalize(path);
        if (!IsUnder(path, _directory))
        {
            return;
        }

        if (Directory.Exists(path) && !FilesUnder(path).Any(f => !IsProjectFile(f)))
        {
            AddFolder(path);
            RemoveFolderItemsAbove(path);
            return;
        }

        IncludeInProject(path);
    }

    /// <summary>Adds links to files outside the project's folder, shown in <paramref name="folder"/> (files inside are just included).</summary>
    public void AddLinks(IEnumerable<string> files, string folder)
    {
        folder = Normalize(folder);
        foreach (var file in files.Select(Normalize))
        {
            if (IsUnder(file, _directory))
            {
                IncludeInProject(file);
            }
            else if (!FileElements(file).Any())
            {
                var relativeFolder = IsUnder(folder, _projectDirectory) ? System.IO.Path.GetRelativePath(_projectDirectory, folder).Replace('/', '\\') : string.Empty;
                var link = relativeFolder.Length == 0 ? System.IO.Path.GetFileName(file) : relativeFolder + "\\" + System.IO.Path.GetFileName(file);
                Add(DefaultItemType(file), Value(file)).AddMetadata(ItemMetadataNames.Link, link, expressAsAttribute: false);
            }
        }
    }

    /// <summary>The order of a shared project's items isn't a compile order: each importing project has its own.</summary>
    public void Move(string file, string target, bool after) =>
        throw new InvalidOperationException($"The files of the shared project {System.IO.Path.GetFileName(Project)} have no order of their own.");

    /// <summary>Applies items carried from another project to the files that arrived in this one.</summary>
    public void Receive(string root, IEnumerable<ProjectItems.CarriedItem> items)
    {
        foreach (var item in items)
        {
            var file = item.RelativePath.Length == 0 ? Normalize(root) : Normalize(System.IO.Path.Combine(root, item.RelativePath));
            var metadata = item.Metadata.Where(m => !m.Key.Equals(ItemMetadataNames.Link, StringComparison.OrdinalIgnoreCase)).ToDictionary(m => m.Key, m => (string?)m.Value, StringComparer.OrdinalIgnoreCase);
            Set(file, item.ItemType, metadata);
        }
    }

    // ------------------------------------------------------------------ elements

    /// <summary>The unconditioned <c>Include</c> items of the file's top-level, unconditioned item groups.</summary>
    private IEnumerable<ProjectItemElement> Items() =>
        Xml.ItemGroups.Where(g => g.Parent == Xml && g.Condition.Length == 0).SelectMany(g => g.Items).Where(i => i.Condition.Length == 0 && i.Include.Length > 0);

    private IEnumerable<ProjectItemElement> FileElements(string file) =>
        Items().Where(e => !e.ItemType.Equals("Folder", StringComparison.OrdinalIgnoreCase) && SharedProject.FullPath(_directory, e.Include) is { } full && SamePath(full, file));

    /// <summary>Adds an item to the group that holds the items of its type, else to a new group at the end.</summary>
    private ProjectItemElement Add(string type, string include)
    {
        var group = Xml.ItemGroups.FirstOrDefault(g => g.Parent == Xml && g.Condition.Length == 0 && g.Items.Any(i => i.ItemType.Equals(type, StringComparison.OrdinalIgnoreCase) && i.Include.Length > 0));
        if (group is null)
        {
            group = Xml.CreateItemGroupElement();
            Xml.AppendChild(group);
        }

        return group.AddItem(type, include);
    }

    private static void Remove(ProjectItemElement element)
    {
        var group = element.Parent;
        group.RemoveChild(element);
        if (group.Count == 0)
        {
            group.Parent.RemoveChild(group);
        }
    }

    /// <summary>The <c>Folder</c> items of the folders <paramref name="path"/> is in, and its own when it holds an item now.</summary>
    private void RemoveFolderItemsAbove(string path)
    {
        foreach (var element in Items().Where(e => e.ItemType.Equals("Folder", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (SharedProject.FullPath(_directory, element.Include) is { } folder
                && (IsUnder(path, folder) || (SamePath(path, folder) && Items().Any(i => i != element && SharedProject.FullPath(_directory, i.Include) is { } full && IsUnder(full, folder)))))
            {
                Remove(element);
            }
        }
    }

    /// <summary>The item type a file gets when it is included.</summary>
    private static string DefaultItemType(string file) => System.IO.Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".cs" or ".vb" or ".fs" => "Compile",
        ".resx" => "EmbeddedResource",
        ".xaml" => "Page",
        ".axaml" => "AvaloniaXaml",
        _ => "None",
    };

    /// <summary>The shared project's own files: they aren't items of it.</summary>
    private static bool IsProjectFile(string file) => SharedProject.Is(file) || SharedProject.IsItemsFile(file);

    private static IEnumerable<string> FilesUnder(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            yield return file;
        }

        foreach (var directory in Directory.EnumerateDirectories(folder).Where(d => !s_skippedFolders.Contains(System.IO.Path.GetFileName(d))))
        {
            foreach (var file in FilesUnder(directory))
            {
                yield return file;
            }
        }
    }

    // ------------------------------------------------------------------ paths

    /// <summary>The path as the items file writes it: after <c>$(MSBuildThisFileDirectory)</c>, with backslashes.</summary>
    private string Value(string path) => SharedProject.ThisFileDirectory + System.IO.Path.GetRelativePath(_directory, path).Replace('/', '\\');

    private static string Normalize(string path) => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));

    private static bool SamePath(string a, string b) => string.Equals(a, b, s_pathComparison);

    private static bool IsUnder(string path, string directory) =>
        path.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(directory) + System.IO.Path.DirectorySeparatorChar, s_pathComparison);

    private static bool IsSameOrUnder(string path, string root) => SamePath(path, root) || IsUnder(path, root);
}
