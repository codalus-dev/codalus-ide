using Codalus.LanguageServices.Host.Features;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// The documentation comment template typed with <c>///</c> lines up with its member, wherever the <c>///</c> was typed: on
/// an empty line's first column above an indented property it went to the first column (issue 694).
/// </summary>
public sealed class DocCommentTemplateTests
{
    /// <summary>The text after the template for the <c>///</c> on <paramref name="code"/>'s line holding it, with the caret as <c>|</c>.</summary>
    private static async Task<string> ApplyAsync(string code)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.CurrentSolution.AddProject("Docs", "Docs", LanguageNames.CSharp);
        var text = SourceText.From(code);
        var document = project.AddDocument("Service.cs", text);
        var line = text.Lines.First(l => l.ToString().Trim() == "///");
        var template = await EditingFeatures.TemplateAsync(document, new Position(line.LineNumber, line.End - line.Start), TestContext.Current.CancellationToken);
        Assert.NotNull(template);

        var edit = template.Edit;
        var start = text.Lines[edit.Range.Start.Line].Start + edit.Range.Start.Character;
        var end = text.Lines[edit.Range.End.Line].Start + edit.Range.End.Character;
        var after = text.WithChanges(new TextChange(TextSpan.FromBounds(start, end), edit.NewText));
        var caret = after.Lines[template.Caret.Line].Start + template.Caret.Character;
        return after.ToString().Insert(caret, "|");
    }

    [Theory]
    [InlineData("")] // an empty line, the caret on its first column
    [InlineData("  ")] // less than the member
    [InlineData("        ")] // more
    public async Task The_template_lines_up_with_an_indented_member(string typedAt)
    {
        var result = await ApplyAsync($$"""
            public class MyClass
            {
            {{typedAt}}///
                public bool IsExecuting { get; set; }
            }
            """);

        Assert.Equal("""
            public class MyClass
            {
                /// <summary>
                /// |
                /// </summary>
                public bool IsExecuting { get; set; }
            }
            """, result);
    }

    [Fact]
    public async Task A_template_at_the_members_indentation_keeps_it_with_tabs_and_parameters()
    {
        var result = await ApplyAsync("class Orders\n{\n\t///\n\tpublic int Count(string status) => 0;\n}\n");

        Assert.Equal("class Orders\n{\n\t/// <summary>\n\t/// |\n\t/// </summary>\n\t/// <param name=\"status\"></param>\n\t/// <returns></returns>\n\tpublic int Count(string status) => 0;\n}\n", result);
    }

    [Fact]
    public async Task An_empty_line_above_tab_indented_member_takes_its_tabs()
    {
        var result = await ApplyAsync("class Orders\n{\n///\n\tvoid Ship() { }\n}\n");

        Assert.Equal("class Orders\n{\n\t/// <summary>\n\t/// |\n\t/// </summary>\n\tvoid Ship() { }\n}\n", result);
    }
}
