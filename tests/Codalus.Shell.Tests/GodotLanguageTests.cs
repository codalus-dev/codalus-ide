using AvaloniaEdit.Document;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Editor;
using Codalus.Workbench.Languages;

namespace Codalus.Shell.Tests;

/// <summary>
/// A Godot game's files (ADR 0121): GDScript, shaders, scenes and resources open with their language and are colored by
/// godot-vscode-plugin's grammars, shipped next to the shell; a scene's resource grammar colors the GDScript inside it.
/// </summary>
public sealed class GodotLanguageTests
{
    private static (LanguageRegistry Languages, TextMateSupport TextMate) Create()
    {
        var languages = new LanguageRegistry();
        BuiltInLanguages.Register(languages);
        return (languages, new TextMateSupport(languages) { Log = line => Assert.Fail(line) });
    }

    [Theory]
    [InlineData("player.gd", "gdscript", "source.gdscript")]
    [InlineData("water.gdshader", "gdshader", "source.gdshader")]
    [InlineData("noise.gdshaderinc", "gdshader", "source.gdshader")]
    [InlineData("main.tscn", "gdscene", "source.gdresource")]
    [InlineData("theme.tres", "gdresource", "source.gdresource")]
    [InlineData("project.godot", "gdresource", "source.gdresource")]
    [InlineData("icon.svg.import", "gdresource", "source.gdresource")]
    [InlineData("export_presets.cfg", "ini", "source.ini")]
    [InlineData("Main.cs.uid", LanguageRegistry.PlainText, null)]
    public void A_godot_file_opens_with_its_language_and_grammar(string file, string language, string? scope)
    {
        var (languages, textMate) = Create();

        Assert.Equal(language, languages.ForFile(Path.Combine("game", file))?.Id);
        Assert.Equal(scope, textMate.ScopeFor(language));
        if (scope is not null)
        {
            Assert.NotNull(textMate.TokenizerFor(language));
            Assert.NotNull(textMate.ConfigurationFor(language));
        }
    }

    [Fact]
    public void GDScript_keywords_and_comments_are_colored()
    {
        var (_, textMate) = Create();
        var colorizer = new GrammarColorizer();
        var document = new TextDocument("extends Node\n# a comment\nfunc _ready() -> void:\n\tpass\n");

        colorizer.Tokenize(document, textMate.TokenizerFor("gdscript")!);

        Assert.Equal(Array.IndexOf(TokenTypes.All, "keyword"), colorizer.TokenAt(0, 0)); // extends
        Assert.Equal(Array.IndexOf(TokenTypes.All, "comment"), colorizer.TokenAt(1, 2));
        Assert.Equal(Array.IndexOf(TokenTypes.All, "keyword"), colorizer.TokenAt(2, 0)); // func
        Assert.Equal("#", textMate.ConfigurationFor("gdscript")?.LineComment);
        Assert.Equal(";", textMate.ConfigurationFor("gdscene")?.LineComment);
        Assert.Equal("//", textMate.ConfigurationFor("gdshader")?.LineComment);
    }
}
