using System.Xml;
using System.Xml.Linq;
using Codalus.Projects.Protocol;

namespace Codalus.Projects.Host;

/// <summary>
/// Shared projects (<c>.shproj</c>): a project with no output of its own, whose files are listed in a
/// <c>.projitems</c> file that other projects import. The <c>.shproj</c> imports the classic IDE's
/// <c>CodeSharing</c> targets, which the .NET SDK doesn't have, so it is never evaluated or built: its items are read
/// from the <c>.projitems</c>' XML, and they compile into each project that imports that file.
/// </summary>
internal static class SharedProject
{
    /// <summary>What a <c>.projitems</c> file writes before every path: the folder the file is in.</summary>
    public const string ThisFileDirectory = "$(MSBuildThisFileDirectory)";

    public static bool Is(string path) => path.EndsWith(".shproj", StringComparison.OrdinalIgnoreCase);

    /// <summary>A shared project's items file (<c>.projitems</c>).</summary>
    public static bool IsItemsFile(string path) => path.EndsWith(".projitems", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The <c>.projitems</c> file the shared project imports (the import labeled <c>Shared</c>, else the first one), or
    /// the file of its own name next to it; null when there is none or the project file can't be read.
    /// </summary>
    public static string? ItemsFile(string path)
    {
        try
        {
            return ItemsFile(path, XDocument.Load(path));
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ItemsFile(string path, XDocument document)
    {
        var folder = Path.GetDirectoryName(path)!;
        var imports = document.Descendants()
            .Where(e => e.Name.LocalName == "Import" && e.Attribute("Project") is { } project && IsItemsFile(project.Value) && !project.Value.Contains('$', StringComparison.Ordinal))
            .ToList();
        if ((imports.FirstOrDefault(e => string.Equals(e.Attribute("Label")?.Value, "Shared", StringComparison.OrdinalIgnoreCase)) ?? imports.FirstOrDefault()) is { } import)
        {
            return Path.GetFullPath(Path.Combine(folder, import.Attribute("Project")!.Value.Replace('\\', Path.DirectorySeparatorChar)));
        }

        var sameName = Path.ChangeExtension(path, ".projitems");
        return File.Exists(sameName) ? sameName : null;
    }

    /// <summary>
    /// The full path an item's <c>Include</c> names: after <see cref="ThisFileDirectory"/>, or relative to the file's
    /// folder. Null for a wildcard and for a value with another property or an item list in it.
    /// </summary>
    public static string? FullPath(string itemsDirectory, string value)
    {
        value = value.Trim();
        if (value.StartsWith(ThisFileDirectory, StringComparison.OrdinalIgnoreCase))
        {
            value = value[ThisFileDirectory.Length..];
        }

        if (value.Length == 0 || value.IndexOfAny(['*', '?', '$', '@', '%']) >= 0)
        {
            return null;
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(itemsDirectory, value.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar))));
    }

    public static EvaluatedProject Read(string path, string name)
    {
        XDocument document;
        try
        {
            document = XDocument.Load(path);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return Failed(path, name, ex.Message);
        }

        if (ItemsFile(path, document) is not { } itemsFile)
        {
            return Loaded(path, name, [], [$"{Path.GetFileName(path)} imports no .projitems file, so it has no files."], []);
        }

        if (!File.Exists(itemsFile))
        {
            return Loaded(path, name, [], [$"{Path.GetFileName(itemsFile)}, which lists the files of {Path.GetFileName(path)}, was not found."], [itemsFile]);
        }

        XDocument items;
        try
        {
            items = XDocument.Load(itemsFile);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return Failed(path, name, $"{Path.GetFileName(itemsFile)}: {ex.Message}") with { Imports = [itemsFile] };
        }

        var folder = Path.GetDirectoryName(path)!;
        var itemsFolder = Path.GetDirectoryName(itemsFile)!;
        var result = new List<ProjectItemInfo>();
        var seen = new HashSet<(string, string)>();
        foreach (var item in (items.Root?.Elements() ?? []).Where(g => g.Name.LocalName == "ItemGroup").Elements())
        {
            var kind = item.Name.LocalName;
            if (item.Attribute("Include") is not { } include || !ProjectEvaluator.ShowsItemType(kind))
            {
                continue;
            }

            foreach (var value in include.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (FullPath(itemsFolder, value) is not { } full || !seen.Add((kind.ToUpperInvariant(), full)))
                {
                    continue;
                }

                var link = Metadata(item, "Link");
                var dependentUpon = Metadata(item, "DependentUpon");
                var inside = full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                result.Add(new ProjectItemInfo(kind, full, link?.Replace('\\', Path.DirectorySeparatorChar) ?? (inside ? null : Path.GetFileName(full)), dependentUpon));
            }
        }

        return Loaded(path, name, result, [], [itemsFile]);
    }

    /// <summary>An item's metadata, written as a child element or as an attribute; null when empty or with a property in it.</summary>
    private static string? Metadata(XElement item, string name)
    {
        var value = (item.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? item.Attribute(name)?.Value)?.Trim();
        return string.IsNullOrEmpty(value) || value.Contains('$', StringComparison.Ordinal) ? null : value;
    }

    private static EvaluatedProject Loaded(string path, string name, List<ProjectItemInfo> items, string[] diagnostics, IReadOnlyList<string> imports) =>
        new(new ProjectInfo(path, name, ProjectStates.Loaded, null, [], null, [.. items], [], diagnostics, true), imports);

    private static EvaluatedProject Failed(string path, string name, string error) =>
        new(new ProjectInfo(path, name, ProjectStates.Failed, error, [], null, [], [], [], false), []);
}
