using Codalus.GDScript.Host.Project;
using Codalus.GDScript.Host.Semantics;
using Codalus.LanguageServices.Protocol;

namespace Codalus.GDScript.Host.Features;

/// <summary>
/// <c>codalus/godotTests</c> (M77c, ADR 0141): the GDScript test suites of the workspace's Godot projects, found in the
/// source as GdUnit4's and GUT's own runners find them. A suite is a script whose class extends GdUnit4's
/// <c>GdUnitTestSuite</c> or GUT's <c>GutTest</c> (or <c>res://addons/gut/test.gd</c>), itself or through the project's
/// own base scripts; its tests are its <c>test_</c> functions. The frameworks' own scripts, under <c>res://addons/</c>,
/// aren't suites.
/// </summary>
internal static class TestsFeature
{
    public const string GdUnit4 = "gdunit4";
    public const string Gut = "gut";

    /// <summary>How many bases are followed before a script is taken for none of the frameworks' (a loop, a long chain).</summary>
    private const int MaxDepth = 16;

    public static GodotTestsResult Find(IEnumerable<GodotProject> projects, CancellationToken cancellationToken)
    {
        var result = new List<GodotTestProject>();
        foreach (var project in projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var suites = new List<GodotTestSuite>();
            foreach (var script in project.Scripts(cancellationToken))
            {
                if (script.Tree is not { } tree || script.ResPath.StartsWith("res://addons/", StringComparison.Ordinal)
                    || Framework(project, script, 0) is not { } framework)
                {
                    continue;
                }

                var tests = tree.Members
                    .Where(m => m.Type == ClassNode.Member.MemberType.Function)
                    .Select(m => m.Function)
                    .Where(f => f.Identifier is { } id && id.Name.StartsWith("test_", StringComparison.Ordinal) && !f.IsStatic && Syntax.HasOffsets(id))
                    .Select(f => new GodotTestCase(f.Identifier!.Name, script.Text.RangeOf(f.Identifier.StartOffset, f.Identifier.EndOffset)))
                    .ToArray();
                var name = script.ClassName ?? Path.GetFileNameWithoutExtension(script.Path);
                var range = tree.Identifier is { } id && Syntax.HasOffsets(id)
                    ? script.Text.RangeOf(id.StartOffset, id.EndOffset)
                    : tree.ExtendsStartOffset >= 0 ? script.Text.RangeOf(tree.ExtendsStartOffset, tree.ExtendsEndOffset) : script.Text.RangeOf(0, 0);
                suites.Add(new GodotTestSuite(DocumentUris.FromPath(script.Path), script.ResPath, name, framework, range, tests));
            }

            var frameworks = new List<string>();
            if (File.Exists(Path.Combine(project.Root, "addons", "gdUnit4", "plugin.cfg")))
            {
                frameworks.Add(GdUnit4);
            }

            if (File.Exists(Path.Combine(project.Root, "addons", "gut", "plugin.cfg")))
            {
                frameworks.Add(Gut);
            }

            if (suites.Count > 0 || frameworks.Count > 0)
            {
                result.Add(new GodotTestProject(project.Root, [.. frameworks], [.. suites.OrderBy(s => s.ResPath, StringComparer.Ordinal)]));
            }
        }

        return new GodotTestsResult([.. result]);
    }

    /// <summary>The framework whose suite <paramref name="script"/> is, following its bases; null for none.</summary>
    private static string? Framework(GodotProject project, ScriptAnalysis script, int depth)
    {
        if (depth > MaxDepth || script.Tree is not { } tree)
        {
            return null;
        }

        if (tree.ExtendsPath is { Length: > 0 } path)
        {
            if (path.Equals("res://addons/gut/test.gd", StringComparison.Ordinal))
            {
                return Gut;
            }

            if (path.EndsWith("/GdUnitTestSuite.gd", StringComparison.Ordinal) && path.StartsWith("res://addons/gdUnit4/", StringComparison.Ordinal))
            {
                return GdUnit4;
            }

            return project.ScriptAt(path) is { } based ? Framework(project, based, depth + 1) : null;
        }

        if (tree.Extends is [{ } first, ..])
        {
            switch (first.Name)
            {
                case "GdUnitTestSuite":
                    return GdUnit4;
                case "GutTest":
                    return Gut;
            }

            return project.ClassNameScript(first.Name) is { } basePath && project.Script(basePath) is { } based
                ? Framework(project, based, depth + 1)
                : null;
        }

        return null;
    }
}
