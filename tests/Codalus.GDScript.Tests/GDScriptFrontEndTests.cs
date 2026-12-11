namespace Codalus.GDScript.Tests;

/// <summary>What the port adds to Godot's front end (UTF-16 offsets) and the parts Godot's scripts don't cover.</summary>
public sealed class GDScriptFrontEndTests
{
    private static List<Token> Tokens(string source)
    {
        var tokenizer = new GDScriptTokenizer();
        tokenizer.SetSourceCode(source);
        var tokens = new List<Token>();
        Token token;
        do
        {
            token = tokenizer.Scan();
            tokens.Add(token);
        }
        while (token.Type != TokenType.Eof);
        return tokens;
    }

    [Fact]
    public void Tokens_have_lines_columns_and_offsets()
    {
        const string source = "var x = 1\nfunc f():\n\treturn x\n";
        var tokens = Tokens(source);

        Assert.Equal(
            [
                TokenType.Var, TokenType.Identifier, TokenType.Equal, TokenType.Literal, TokenType.Newline,
                TokenType.Func, TokenType.Identifier, TokenType.ParenthesisOpen, TokenType.ParenthesisClose, TokenType.Colon, TokenType.Newline,
                TokenType.Indent, TokenType.Return, TokenType.Identifier, TokenType.Newline, TokenType.Dedent, TokenType.Eof,
            ],
            tokens.Select(t => t.Type));

        foreach (var token in tokens.Where(t => t.Type is TokenType.Identifier or TokenType.Literal or TokenType.Var or TokenType.Func or TokenType.Return))
        {
            Assert.Equal(token.Source, source[token.StartOffset..token.EndOffset]);
        }

        var ret = tokens.Single(t => t.Type == TokenType.Return);
        Assert.Equal((3, 2, 3, 8), (ret.StartLine, ret.StartColumn, ret.EndLine, ret.EndColumn));
        Assert.Equal(source.IndexOf("return", StringComparison.Ordinal), ret.StartOffset);
    }

    [Fact]
    public void Offsets_count_UTF16_units_where_columns_count_characters()
    {
        const string source = "var s = \"\U0001F600\"; var t = 2\n";
        var tokens = Tokens(source);

        var literal = tokens.First(t => t.Type == TokenType.Literal);
        Assert.Equal("\U0001F600", literal.Literal.ToString());
        Assert.Equal(9, literal.StartColumn);
        Assert.Equal(12, literal.EndColumn); // One character between the quotes.
        Assert.Equal("\"\U0001F600\"", source[literal.StartOffset..literal.EndOffset]);

        var t = tokens.Single(x => x.Type == TokenType.Identifier && x.Literal.ToString() == "t");
        Assert.Equal(18, t.StartColumn);
        Assert.Equal("t", source[t.StartOffset..t.EndOffset]);
    }

    [Fact]
    public void Mixed_indentation_is_an_error()
    {
        var tokens = Tokens("func f():\n\t pass\n");
        var error = Assert.Single(tokens, t => t.Type == TokenType.Error);
        Assert.Equal("Mixed use of tabs and spaces for indentation.", error.Literal.ToString());
    }

    [Fact]
    public void Comments_are_kept_by_line()
    {
        var tokenizer = new GDScriptTokenizer();
        tokenizer.SetSourceCode("# first\nvar x = 1 # second\n");
        while (tokenizer.Scan().Type != TokenType.Eof)
        {
        }

        Assert.Equal(new CommentData("# first", true), tokenizer.Comments[1]);
        Assert.Equal(new CommentData("# second", false), tokenizer.Comments[2]);
    }

    [Fact]
    public void Nodes_have_source_ranges()
    {
        const string source = "extends Node\n\nvar speed := 10.5\n\nfunc move(delta: float) -> void:\n\tposition.x += speed * delta\n";
        var parser = new GDScriptParser();
        Assert.True(parser.Parse(source, "res://player.gd", false));

        var tree = parser.GetTree()!;
        var variable = tree.GetMember("speed").Variable;
        Assert.Equal("var speed := 10.5", source[variable.StartOffset..variable.EndOffset]);
        Assert.Equal((3, 1), (variable.StartLine, variable.StartColumn));

        var function = tree.GetMember("move").Function;
        Assert.Equal("(delta: float) -> void", function.Signature);
        var statement = Assert.Single(function.Body!.Statements);
        Assert.Equal("position.x += speed * delta", source[statement.StartOffset..statement.EndOffset]);
        Assert.Equal(NodeType.Assignment, statement.Type);
    }

    [Fact]
    public void Errors_have_offsets()
    {
        const string source = "var x = \nvar y = 2\n";
        var parser = new GDScriptParser();
        Assert.False(parser.Parse(source, "res://broken.gd", false));

        var error = parser.GetErrors()[0];
        Assert.Equal("Expected expression for variable initial value after \"=\".", error.Message);
        Assert.Equal(1, error.StartLine);
        Assert.Equal("=", source[error.StartOffset..error.EndOffset]);
    }

    [Fact]
    public void Completion_context_at_the_cursor()
    {
        var parser = new GDScriptParser();
        parser.Parse("extends Node\n\nfunc _ready():\n\tself.￿\n", "res://a.gd", true);

        var context = parser.GetCompletionContext();
        Assert.Equal(CompletionType.Attribute, context.Type);
        Assert.Equal(4, context.CurrentLine);
        Assert.Equal("_ready", context.CurrentFunction!.Identifier!.Name);
    }

    [Fact]
    public void Completion_context_in_call_arguments()
    {
        var parser = new GDScriptParser();
        parser.Parse("func f():\n\tprint(1, ￿)\n", "res://a.gd", true);

        var context = parser.GetCompletionContext();
        Assert.Equal(CompletionType.CallArguments, context.Type);
        Assert.Equal(1, context.CurrentArgument);
        Assert.Equal("print", ((CallNode)context.Node!).FunctionName);
    }

    [Fact]
    public void Parse_body_false_reads_only_the_script_header()
    {
        var parser = new GDScriptParser();
        Assert.True(parser.Parse("@tool\n@icon(\"icon.svg\")\nclass_name Player extends Node\nvar x = \n", "res://actors/player.gd", false, parseBody: false));

        var tree = parser.GetTree()!;
        Assert.True(parser.IsTool());
        Assert.Equal("Player", tree.Identifier!.Name);
        Assert.Equal("res://actors/icon.svg", tree.SimplifiedIconPath);
        Assert.Equal("Node", Assert.Single(tree.Extends).Name);
    }

    [Fact]
    public void Doc_comments_are_parsed()
    {
        const string source = "## A player.\n##\n## Moves around.\n## @tutorial(Guide): https://example.com/guide\nextends Node\n\n## The speed.\n## @deprecated: Use velocity.\nvar speed = 1\n";
        var parser = new GDScriptParser();
        Assert.True(parser.Parse(source, "res://player.gd", false));

        var tree = parser.GetTree()!;
        Assert.Equal("A player.", tree.DocData.Brief);
        Assert.Equal("Moves around.", tree.DocData.Description);
        Assert.Equal(("Guide", "https://example.com/guide"), Assert.Single(tree.DocData.Tutorials));

        var speed = tree.GetMember("speed").Variable;
        Assert.Equal("The speed.", speed.DocData.Description);
        Assert.True(speed.DocData.IsDeprecated);
        Assert.Equal("Use velocity.", speed.DocData.DeprecatedMessage);
    }

    [Fact]
    public void Warnings_treated_as_errors_become_errors()
    {
        var settings = new GDScriptWarningSettings();
        settings.SetLevel(GDScriptWarning.Code.StandaloneExpression, GDScriptWarning.WarnLevel.Error);
        var parser = new GDScriptParser { WarningSettings = settings };
        Assert.True(parser.Parse("func f():\n\t1 + 1\n", "res://a.gd", false));

        parser.ApplyPendingWarnings();
        var error = Assert.Single(parser.GetErrors());
        Assert.Equal("Standalone expression (the line may have no effect). (Warning treated as error.)", error.Message);
        Assert.Equal(2, error.StartLine);
    }
}
