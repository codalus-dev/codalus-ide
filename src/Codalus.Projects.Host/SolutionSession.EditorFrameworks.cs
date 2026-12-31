using Codalus.Projects.Protocol;

namespace Codalus.Projects.Host;

/// <summary>
/// The target framework each project is open for in the editor: the one the user picked, else the one the projects that
/// use it are open for (#943). A test project open for net10.0 whose library was open for net11.0, its first framework, had
/// errors no build has (CS1705: the library uses a higher version of System.Runtime). What a project runs or publishes for
/// doesn't follow its users: that stays the picked framework, or the first.
/// </summary>
internal sealed partial class SolutionSession
{
    private readonly Lock _editorFrameworksGate = new();
    private volatile Dictionary<string, string> _editorFrameworks = [];

    /// <summary>The framework design-time builds of a project with several use.</summary>
    private string EditorFramework(string path, string[] frameworks) =>
        _editorFrameworks.TryGetValue(path, out var framework) && frameworks.Contains(framework, StringComparer.OrdinalIgnoreCase) ? framework
        : PickedFramework(path, frameworks) ?? frameworks[0];

    private string? PickedFramework(string path, string[] frameworks) =>
        _activeFrameworks.TryGetValue(path, out var picked) ? frameworks.FirstOrDefault(f => f.Equals(picked, StringComparison.OrdinalIgnoreCase)) : null;

    /// <summary>
    /// Finds every project's framework again (a framework picked, projects evaluated, added or removed), and returns the
    /// projects that had another one until now: their design-time builds are for the old one.
    /// </summary>
    private List<string> UpdateEditorFrameworks()
    {
        lock (_editorFrameworksGate)
        {
            var loaded = new Dictionary<string, ProjectInfo>(s_pathComparer);
            foreach (var path in ProjectPaths)
            {
                if (_evaluated.TryGetValue(path, out var evaluated) && evaluated.Info is { State: ProjectStates.Loaded, TargetFrameworks.Length: > 0 } info)
                {
                    loaded[path] = info;
                }
            }

            var before = _editorFrameworks;
            var now = EditorFrameworks.Of(loaded, _activeFrameworks, s_pathComparer);
            _editorFrameworks = now;
            return [.. now.Where(n => before.TryGetValue(n.Key, out var old) && !old.Equals(n.Value, StringComparison.OrdinalIgnoreCase)).Select(n => n.Key)];
        }
    }
}
