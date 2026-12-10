using System.Globalization;
using System.Text.RegularExpressions;

namespace Codalus.GDScript.Host.Project;

/// <summary>An autoload of <c>project.godot</c>: its name, its script or scene, whether it's a global variable (<c>*</c>), and its line.</summary>
internal sealed record Autoload(string Name, string ResPath, bool IsGlobal, int Line);

/// <summary>An input action of <c>project.godot</c> (or one of Godot's built-in <c>ui_*</c> actions, with no line).</summary>
internal sealed record InputAction(string Name, int? Line);

/// <summary>What the GDScript host reads from <c>project.godot</c>: autoloads, input actions and GDScript's warning settings.</summary>
internal sealed partial class ProjectSettings
{
    /// <summary>The actions every project has (Godot's <c>input/ui_*</c> defaults).</summary>
    private static readonly string[] s_builtInActions =
    [
        "ui_accept", "ui_select", "ui_cancel", "ui_focus_next", "ui_focus_prev", "ui_left", "ui_right", "ui_up", "ui_down",
        "ui_page_up", "ui_page_down", "ui_home", "ui_end", "ui_cut", "ui_copy", "ui_paste", "ui_undo", "ui_redo",
        "ui_text_completion_query", "ui_text_newline", "ui_text_indent", "ui_text_dedent", "ui_text_backspace", "ui_text_delete",
        "ui_text_caret_left", "ui_text_caret_right", "ui_text_caret_up", "ui_text_caret_down", "ui_text_select_all",
        "ui_graph_duplicate", "ui_graph_delete", "ui_filedialog_up_one_level", "ui_filedialog_refresh", "ui_swap_input_direction",
    ];

    public static ProjectSettings Empty { get; } = new([], [.. s_builtInActions.Select(a => new InputAction(a, null))], DefaultWarnings(), null);

    private ProjectSettings(IReadOnlyList<Autoload> autoloads, IReadOnlyList<InputAction> actions, GDScriptWarningSettings warnings, string? godotVersion)
    {
        Autoloads = autoloads;
        InputActions = actions;
        Warnings = warnings;
        GodotVersion = godotVersion;
    }

    public IReadOnlyList<Autoload> Autoloads { get; }

    public IReadOnlyList<InputAction> InputActions { get; }

    public GDScriptWarningSettings Warnings { get; }

    /// <summary>The Godot version the project was last saved with (<c>config/features</c>'s first entry, <c>4.7</c>), if it says.</summary>
    public string? GodotVersion { get; }

    [GeneratedRegex(@"PackedStringArray\(\s*""(?<version>\d+\.\d+)""")]
    private static partial Regex FeaturesVersion();

    public static ProjectSettings Parse(string text)
    {
        var sections = GodotText.Read(text);
        var autoloads = new List<Autoload>();
        var actions = new List<InputAction>();
        var warnings = DefaultWarnings();
        string? version = null;
        foreach (var section in sections)
        {
            switch (section.Tag)
            {
                case "autoload":
                    foreach (var property in section.Properties)
                    {
                        if (GodotText.String(property.Value) is { Length: > 0 } path)
                        {
                            var global = path.StartsWith('*');
                            autoloads.Add(new Autoload(property.Key, global ? path[1..] : path, global, property.Line));
                        }
                    }

                    break;
                case "input":
                    actions.AddRange(section.Properties.Select(p => new InputAction(p.Key, p.Line)));
                    break;
                case "application":
                    if (section.Property("config/features") is { } features && FeaturesVersion().Match(features) is { Success: true } match)
                    {
                        version = match.Groups["version"].Value;
                    }

                    break;
                case "debug":
                    ApplyWarnings(section, warnings);
                    break;
            }
        }

        foreach (var builtIn in s_builtInActions)
        {
            if (!actions.Any(a => a.Name == builtIn))
            {
                actions.Add(new InputAction(builtIn, null));
            }
        }

        return new ProjectSettings(autoloads, actions, warnings, version);
    }

    /// <summary>Godot's defaults: each warning at its level, and no warnings in <c>res://addons</c> (<c>directory_rules</c>).</summary>
    private static GDScriptWarningSettings DefaultWarnings()
    {
        var settings = new GDScriptWarningSettings();
        settings.DirectoryRules.Add(new GDScriptWarningSettings.WarningDirectoryRule("res://addons/", GDScriptWarningSettings.WarningDirectoryRule.Decision.Exclude));
        return settings;
    }

    // `gdscript/warnings/enable=false`, `gdscript/warnings/unused_variable=2` (0 ignore, 1 warn, 2 error).
    private static void ApplyWarnings(GodotSection section, GDScriptWarningSettings settings)
    {
        const string Prefix = "gdscript/warnings/";
        foreach (var property in section.Properties.Where(p => p.Key.StartsWith(Prefix, StringComparison.Ordinal)))
        {
            var name = property.Key[Prefix.Length..];
            if (name == "enable")
            {
                settings.IsProjectIgnoringWarnings = property.Value == "false";
                continue;
            }

            if (name == "directory_rules")
            {
                ApplyDirectoryRules(property.Value, settings);
                continue;
            }

            var code = GDScriptWarning.GetCodeFromName(name.ToUpperInvariant());
            if (code != GDScriptWarning.Code.WarningMax && int.TryParse(property.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level) && level is >= 0 and <= 2)
            {
                settings.SetLevel(code, (GDScriptWarning.WarnLevel)level);
            }
        }
    }

    [GeneratedRegex(@"""(?<path>res://[^""]*)""\s*:\s*(?<decision>\d)")]
    private static partial Regex DirectoryRule();

    // `{ "res://addons": 0, "res://addons/mine": 1 }`: 0 excludes, 1 includes; the deepest directory first (as Godot sorts them).
    private static void ApplyDirectoryRules(string value, GDScriptWarningSettings settings)
    {
        settings.DirectoryRules.Clear();
        var rules = DirectoryRule().Matches(value)
            .Select(m => (Path: m.Groups["path"].Value.TrimEnd('/') + "/", Decision: m.Groups["decision"].Value == "1"
                ? GDScriptWarningSettings.WarningDirectoryRule.Decision.Include
                : GDScriptWarningSettings.WarningDirectoryRule.Decision.Exclude))
            .OrderByDescending(r => r.Path.Length);
        foreach (var (path, decision) in rules)
        {
            settings.DirectoryRules.Add(new GDScriptWarningSettings.WarningDirectoryRule(path, decision));
        }
    }
}
