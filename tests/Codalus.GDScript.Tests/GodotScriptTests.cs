using System.Reflection;
using System.Text;

namespace Codalus.GDScript.Tests;

/// <summary>
/// Runs Godot's own GDScript test scripts (<c>GodotTests/</c>, copied from Godot 4.7.2-stable) through the ported
/// tokenizer and parser, and checks what Godot's test runner checks at the parser stage: a parser error test's first
/// error message, no parser error in every other test, and the warnings the parser raises.
/// </summary>
public sealed class GodotScriptTests
{
    // The warnings Godot's parser raises (the analyzer raises the rest). RETURN_VALUE_DISCARDED is the parser's only for
    // "preload".
    private static readonly HashSet<string> s_parserWarnings = new(StringComparer.Ordinal)
    {
        "EMPTY_FILE",
        "STANDALONE_EXPRESSION",
        "STANDALONE_TERNARY",
        "UNREACHABLE_CODE",
        "UNREACHABLE_PATTERN",
        "CONFUSABLE_IDENTIFIER",
    };

    // Scripts the port can't pass yet, each with the reason. Empty when every script passes.
    private static readonly Dictionary<string, string> s_skipped = new(StringComparer.Ordinal)
    {
    };

    private static string Root => Path.Combine(
        typeof(GodotScriptTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CodalusRepoRoot").Value!,
        "tests", "Codalus.GDScript.Tests", "GodotTests");

    public static TheoryData<string> ParserScripts() => Scripts("parser");

    public static TheoryData<string> AnalyzerScripts() => Scripts("analyzer");

    public static TheoryData<string> RuntimeScripts() => Scripts("runtime");

    private static TheoryData<string> Scripts(string folder)
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, folder), "*.gd", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            // Godot's runner skips `*.notest.gd` (helpers other tests load); every other script has its expected output.
            if (file.EndsWith(".notest.gd", StringComparison.Ordinal) || !File.Exists(Path.ChangeExtension(file, ".out")))
            {
                continue;
            }
            data.Add(Path.GetRelativePath(Root, file).Replace('\\', '/'));
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(ParserScripts))]
    public void Parser_script_matches_Godot(string script) => Check(script);

    [Theory]
    [MemberData(nameof(AnalyzerScripts))]
    public void Analyzer_script_parses_as_in_Godot(string script) => Check(script);

    [Theory]
    [MemberData(nameof(RuntimeScripts))]
    public void Runtime_script_parses_as_in_Godot(string script) => Check(script);

    [Fact]
    public void Every_script_folder_has_tests()
    {
        Assert.True(ParserScripts().Count > 180);
        Assert.True(AnalyzerScripts().Count > 150);
        Assert.True(RuntimeScripts().Count > 100);
    }

    private static void Check(string script)
    {
        if (s_skipped.TryGetValue(script, out var reason))
        {
            Assert.Skip(reason);
        }

        var path = Path.Combine(Root, script);
        var expected = File.ReadAllText(Path.ChangeExtension(path, ".out"), Encoding.UTF8).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var status = expected[0].Trim();

        var parser = new GDScriptParser { WarningSettings = TestWarningSettings() };
        var source = File.ReadAllText(path, Encoding.UTF8);
        var ok = parser.Parse(source, "res://" + script, false);

        Assert.Empty(parser.InternalErrors);

        if (status == "GDTEST_PARSER_ERROR")
        {
            Assert.False(ok, "The script parsed without errors.");
            Assert.Equal(expected[1], parser.GetErrors()[0].Message);
            return;
        }

        Assert.True(ok, "Unexpected parser errors:\n" + string.Join('\n', parser.GetErrors().Select(e => $"{e.StartLine}:{e.StartColumn}: {e.Message}")));

        if (status is "GDTEST_OK" or "GDTEST_RUNTIME_ERROR")
        {
            WarningIgnoreApplier.Apply(parser);
            Assert.Empty(parser.GetErrors());

            var expectedWarnings = expected.Where(l => l.StartsWith("~~ WARNING at line ", StringComparison.Ordinal)).Where(IsParserWarning).ToList();
            var actualWarnings = parser.GetWarnings().Select(w => $"~~ WARNING at line {w.StartLine}: ({w.GetName()}) {w.GetMessage()}").ToList();
            Assert.Equal(expectedWarnings, actualWarnings);
        }
    }

    private static bool IsParserWarning(string line)
    {
        var open = line.IndexOf('(', StringComparison.Ordinal);
        var close = line.IndexOf(')', open + 1);
        var code = line[(open + 1)..close];
        return s_parserWarnings.Contains(code) || (code == "RETURN_VALUE_DISCARDED" && line.Contains("\"preload()\"", StringComparison.Ordinal));
    }

    // Godot's test runner sets every warning to WARN but UNTYPED_DECLARATION and INFERRED_DECLARATION.
    private static GDScriptWarningSettings TestWarningSettings()
    {
        var settings = new GDScriptWarningSettings();
        for (var code = (GDScriptWarning.Code)0; code < GDScriptWarning.Code.WarningMax; code++)
        {
            if (code is GDScriptWarning.Code.UntypedDeclaration or GDScriptWarning.Code.InferredDeclaration)
            {
                continue;
            }
            settings.SetLevel(code, GDScriptWarning.WarnLevel.Warn);
        }
        return settings;
    }
}
