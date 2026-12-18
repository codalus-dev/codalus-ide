namespace Codalus.LanguageServices.Host.Godot;

/// <summary>
/// Checks a Godot game's open C# again when its scenes, <c>project.godot</c>, uids or files change (ADR 0121): the
/// analyzers made again (<see cref="DiagnosticsService.AnalyzerInputsChanged"/>), and each open C# file in the game's
/// folder scheduled as if edited.
/// </summary>
internal sealed class GodotChecks : IDisposable
{
    private readonly WorkspaceManager _workspace;
    private readonly DiagnosticsService _diagnostics;
    private readonly GodotGames _games;

    public GodotChecks(WorkspaceManager workspace, DiagnosticsService diagnostics, GodotGames games)
    {
        _workspace = workspace;
        _diagnostics = diagnostics;
        _games = games;
        _games.Changed += GameChanged;
    }

    private void GameChanged(string root)
    {
        var inGame = _workspace.OpenPaths
            .Where(p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && IsUnder(root, p))
            .ToList();
        if (inGame.Count == 0)
        {
            return;
        }

        _diagnostics.AnalyzerInputsChanged();
        foreach (var path in inGame)
        {
            _diagnostics.DocumentChanged(path);
        }
    }

    private static bool IsUnder(string root, string path) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, Paths.Comparer == StringComparer.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    public void Dispose() => _games.Changed -= GameChanged;
}
