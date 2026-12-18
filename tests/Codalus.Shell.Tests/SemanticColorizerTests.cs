using Avalonia.Headless.XUnit;
using AvaloniaEdit.Document;
using Codalus.LanguageServices.Protocol;
using Codalus.Shell.Editor;

namespace Codalus.Shell.Tests;

/// <summary>The semantic tokens an edit moves with the text until the language service answers (issue #710).</summary>
public sealed class SemanticColorizerTests
{
    private static readonly int Keyword = TokenTypes.IndexOf("keyword");
    private static readonly int Comment = TokenTypes.IndexOf("comment");
    private static readonly int Class = TokenTypes.IndexOf("class");

    /// <summary>A document whose edits reach the colorizer as the editor's do, before the text changes.</summary>
    private static (TextDocument Document, SemanticColorizer Colorizer) Create(string text, int[] tokens)
    {
        var document = new TextDocument(text);
        var colorizer = new SemanticColorizer();
        colorizer.Apply(0, document.LineCount, tokens);
        document.Changing += (_, e) => colorizer.OnDocumentChanging(e, document);
        return (document, colorizer);
    }

    private static int[] Types(SemanticColorizer colorizer, int line, int length) =>
        [.. Enumerable.Range(0, length).Select(c => colorizer.TokenAt(line, c))];

    [AvaloniaFact]
    public void Typing_at_the_end_of_a_line_comment_keeps_the_line_colored()
    {
        // "int x; // abc": the edited line used to lose every color until the service answered, so it blinked.
        var (document, colorizer) = Create("int x; // abc\nint y;", [0, 0, 3, Keyword, 0, 0, 7, 6, Comment, 0, 1, 0, 3, Keyword, 0]);
        foreach (var c in " def")
        {
            document.Insert(document.GetLineByNumber(1).EndOffset, c.ToString());
            Assert.Equal(Keyword, colorizer.TokenAt(0, 0));
            Assert.All(Enumerable.Range(7, document.GetLineByNumber(1).Length - 7), column => Assert.Equal(Comment, colorizer.TokenAt(0, column)));
        }

        Assert.Equal(Keyword, colorizer.TokenAt(1, 0));
    }

    [AvaloniaFact]
    public void Typing_inside_a_comment_grows_it_and_shifts_what_follows()
    {
        var (document, colorizer) = Create("/* ab */ Foo", [0, 0, 8, Comment, 0, 0, 9, 3, Class, 0]);
        document.Insert(4, "xyz"); // "/* axyzb */ Foo"
        Assert.All(Enumerable.Range(0, 11), column => Assert.Equal(Comment, colorizer.TokenAt(0, column)));
        Assert.Equal(-1, colorizer.TokenAt(0, 11));
        Assert.Equal([Class, Class, Class], Types(colorizer, 0, 15)[12..]);

        // Text typed after a block comment is not the comment.
        document.Insert(11, "x");
        Assert.Equal(-1, colorizer.TokenAt(0, 11));
    }

    [AvaloniaFact]
    public void A_name_takes_in_the_letters_typed_after_it_but_not_punctuation()
    {
        var (document, colorizer) = Create("Foo x", [0, 0, 3, Class, 0]);
        document.Insert(3, "o");
        Assert.Equal(Class, colorizer.TokenAt(0, 3));
        document.Insert(4, "(");
        Assert.Equal(-1, colorizer.TokenAt(0, 4));

        // Typing before a token moves it.
        document.Insert(0, "  ");
        Assert.Equal([-1, -1, Class, Class, Class, Class, -1], Types(colorizer, 0, 7));
    }

    [AvaloniaFact]
    public void Deleting_shrinks_a_token_and_drops_it_when_it_goes()
    {
        var (document, colorizer) = Create("int // abc", [0, 0, 3, Keyword, 0, 0, 4, 6, Comment, 0]);
        document.Remove(7, 2); // "int // c"
        Assert.Equal([Keyword, Keyword, Keyword, -1, Comment, Comment, Comment, Comment], Types(colorizer, 0, 8));
        document.Remove(0, 4); // "// c"
        Assert.Equal([Comment, Comment, Comment, Comment, -1], Types(colorizer, 0, 5));
    }

    [AvaloniaFact]
    public void Splitting_and_joining_lines_move_the_tokens_with_the_text()
    {
        var (document, colorizer) = Create("int Foo\nFoo", [0, 0, 3, Keyword, 0, 0, 4, 3, Class, 0, 1, 0, 3, Class, 0]);

        // Enter after "int" with an indent: "int" stays, " Foo" goes down after the indent, the next line moves down.
        document.Insert(3, "\n    ");
        Assert.Equal(Keyword, colorizer.TokenAt(0, 0));
        Assert.Equal([-1, -1, -1, -1, -1, Class, Class, Class], Types(colorizer, 1, 8));
        Assert.Equal(Class, colorizer.TokenAt(2, 0));

        // Joining them back.
        document.Remove(3, 5);
        Assert.Equal([Keyword, Keyword, Keyword, -1, Class, Class, Class], Types(colorizer, 0, 7));
        Assert.Equal(Class, colorizer.TokenAt(1, 0));
        Assert.Equal(-1, colorizer.TokenAt(2, 0));
    }
}
