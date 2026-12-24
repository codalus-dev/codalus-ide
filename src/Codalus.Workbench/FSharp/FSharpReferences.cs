using Codalus.Projects.Protocol;
using Codalus.Workbench.Projects;

namespace Codalus.Workbench.FSharp;

/// <summary>
/// The projects FsAutoComplete reads from their built assemblies (M96, ADR 0153): it compiles only F#, so the C# and
/// Visual Basic projects an F# project references, itself or through other F# projects.
/// </summary>
public static class FSharpReferences
{
    /// <summary>
    /// The projects of other languages <paramref name="project"/> needs built, nearest first. What those reference in
    /// turn isn't listed: their build builds it.
    /// </summary>
    public static IReadOnlyList<string> ReadFromAssemblies(string project, IReadOnlyDictionary<string, ProjectInfo> projects)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(SolutionService.PathComparer) { project };
        var queue = new Queue<string>([project]);
        while (queue.TryDequeue(out var path))
        {
            if (!projects.TryGetValue(path, out var info))
            {
                continue;
            }

            foreach (var reference in info.References.Where(r => r is { Kind: ReferenceKinds.Project, Path: not null }).Select(r => r.Path!))
            {
                if (!seen.Add(reference))
                {
                    continue;
                }

                if (IsFSharp(reference))
                {
                    queue.Enqueue(reference);
                }
                else if (projects.ContainsKey(reference))
                {
                    found.Add(reference);
                }
            }
        }

        return found;
    }

    public static bool IsFSharp(string project) => project.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase);
}
