namespace Codalus.GDScript.Host.Project;

/// <summary>
/// The project as Godot's analyzer reads it (<see cref="IGDScriptProject"/>, <c>res://</c> paths): its scripts as open in
/// the editor or on disk, the resource types of its files, its global classes (<c>class_name</c>), its autoloads and
/// its scenes' root scripts, all from <see cref="GodotProject"/>'s index.
/// </summary>
internal sealed class ProjectScripts(GodotProject project) : IGDScriptProject
{
    // For the resource types Godot's import files state (`.import`), read as Godot's editor file system does.
    private readonly FileSystemGDScriptProject _files = new(project.Root);

    public bool FileExists(string path) =>
        project.FromResPath(path) is { } full && (project.IsOpen(full) || File.Exists(full));

    public string? ReadSourceCode(string path) => project.FromResPath(path) is { } full ? project.ReadText(full) : null;

    public string GetResourceType(string path)
    {
        if (project.FromResPath(path) is not { } full)
        {
            return string.Empty;
        }

        var resPath = project.ToResPath(full);
        return resPath.StartsWith("res://", StringComparison.Ordinal) && !project.IsOpen(full) ? _files.GetResourceType(resPath) : ResourceTypes.FromExtension(resPath);
    }

    public GlobalScriptClass? FindGlobalClass(string name) => project.GlobalClasses().GetValueOrDefault(name);

    public IEnumerable<GlobalScriptClass> GlobalClasses => project.GlobalClasses().Values;

    public AutoloadInfo? FindAutoload(string name) =>
        project.Settings.Autoloads.FirstOrDefault(a => a.Name == name) is { } autoload ? ToInfo(autoload) : null;

    public IEnumerable<AutoloadInfo> Autoloads => project.Settings.Autoloads.Select(ToInfo);

    public string? GetSceneRootScript(string scenePath) =>
        project.FromResPath(scenePath) is { } full && project.Scene(full)?.Root?.Script is { } script && project.FromResPath(script) is { } scriptPath
            ? project.ToResPath(scriptPath)
            : null;

    private static AutoloadInfo ToInfo(Autoload autoload) => new(autoload.Name, autoload.ResPath, autoload.IsGlobal);
}
