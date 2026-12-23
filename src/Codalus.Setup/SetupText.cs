using System.Globalization;
using System.Text.Json;

namespace Codalus.Setup;

/// <summary>The window's texts in Windows' display language: <c>Strings/&lt;language&gt;.json</c>, English when there is none.</summary>
internal sealed class SetupText
{
    public static readonly IReadOnlyList<string> Languages = ["en", "de", "el", "es", "fr", "it", "ja", "pt-BR", "zh-Hans"];

    private readonly Dictionary<string, string> _texts;

    public SetupText(string language)
    {
        using var stream = typeof(SetupText).Assembly.GetManifestResourceStream(language + ".json")
            ?? throw new ArgumentException($"There are no texts for {language}.", nameof(language));
        using var json = JsonDocument.Parse(stream);
        _texts = json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, string> All => _texts;

    public string this[string key] => _texts[key];

    public string Format(string key, params object[] values) => string.Format(CultureInfo.InvariantCulture, _texts[key], values);

    /// <summary>The language for a Windows language identifier (<c>GetUserDefaultUILanguage</c>).</summary>
    public static string LanguageOf(int langId) => (langId & 0x3ff) switch
    {
        0x07 => "de",
        0x08 => "el",
        0x0a => "es",
        0x0c => "fr",
        0x10 => "it",
        0x11 => "ja",
        0x16 => "pt-BR",
        0x04 when langId is 0x0804 or 0x1004 => "zh-Hans", // Traditional Chinese has no translation
        _ => "en",
    };

    /// <summary>A size in whole MB or GB, which reads the same in every language.</summary>
    public static string Size(long bytes) => bytes >= 10L << 30
        ? string.Create(CultureInfo.InvariantCulture, $"{bytes >> 30} GB")
        : string.Create(CultureInfo.InvariantCulture, $"{bytes >> 20} MB");

    /// <summary>What the window says about a folder.</summary>
    public string Describe(InstallFolder folder, long size)
    {
        List<string> lines = [folder.Path];
        if (folder.Problem == FolderProblem.None)
        {
            lines.Add(Format("space", Size(size), Size(folder.Free)));
            if (folder.Nested)
            {
                lines.Add(this["nested"]);
            }
        }
        else
        {
            lines.Add(folder.Problem switch
            {
                FolderProblem.NotAFixedDrive => this["notFixed"],
                FolderProblem.Occupied => this["occupied"],
                FolderProblem.NotWritable => this["notWritable"],
                _ => Format("noSpace", Size(size), Size(folder.Free)),
            });
        }

        return string.Join("\n\n", lines);
    }
}
