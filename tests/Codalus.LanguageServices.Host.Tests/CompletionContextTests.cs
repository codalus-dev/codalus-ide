using Codalus.LanguageServices.Host.Features;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Tests;

/// <summary>
/// The completion list's <c>codalusInCommentOrString</c> (#692): true in comments, documentation comments and a string's
/// text, where the editor offers no snippets; false in code, an interpolation's holes and right after a closing quote.
/// <c>|</c> marks the caret.
/// </summary>
public sealed class CompletionContextTests
{
    private static async Task<bool?> AtCaretAsync(string language, string code)
    {
        var caret = code.IndexOf('|', StringComparison.Ordinal);
        Assert.True(caret >= 0, "no caret in the code");
        using var workspace = new AdhocWorkspace();
        var project = workspace.CurrentSolution.AddProject("Context", "Context", language);
        var document = project.AddDocument(language == LanguageNames.CSharp ? "Service.cs" : "Service.vb", SourceText.From(code.Remove(caret, 1)));
        return await CompletionFeature.InCommentOrStringAsync(document, caret, TestContext.Current.CancellationToken);
    }

    private static Task<bool?> CSharpAsync(string body) => AtCaretAsync(LanguageNames.CSharp, $$"""
        using System;
        using System.Threading;
        using System.Threading.Tasks;

        public sealed class Service
        {
        {{body}}
        }
        """);

    [Theory]
    [InlineData("    /// <exception cref=\"OperationCanceledException\">The operation was canceled.</exception>\n    /// <exc|\n    public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;")]
    [InlineData("    /// <summary>Does something with an exc|</summary>\n    public void Run() { }")]
    [InlineData("    /** <summary>Runs.</summary> <exc| */\n    public void Run() { }")]
    [InlineData("    public void Run()\n    {\n        // catch the exc|\n    }")]
    [InlineData("    public void Run()\n    {\n        // |\n    }")]
    [InlineData("    public void Run()\n    {\n        /* an unfinished comment about exc|\n    }")]
    [InlineData("    public void Run()\n    {\n        var text = \"an exc|\";\n    }")]
    [InlineData("    public void Run()\n    {\n        var text = \"an unfinished exc|\n    }")]
    [InlineData("    public void Run()\n    {\n        var text = @\"a verbatim exc|\";\n    }")]
    [InlineData("    public void Run()\n    {\n        var text = $\"an interpolated exc| {1}\";\n    }")]
    [InlineData("    public void Run()\n    {\n        var text = $\"|\";\n    }")]
    [InlineData("    public void Run()\n    {\n        var text = \"\"\"\n            a raw exc|\n            \"\"\";\n    }")]
    [InlineData("    public void Run()\n    {\n        var c = 'e|';\n    }")]
    public async Task Comments_documentation_comments_and_strings_text_are_in_comment_or_string(string body) =>
        Assert.True(await CSharpAsync(body));

    [Theory]
    [InlineData("    public void Run()\n    {\n        exc|\n    }")]
    [InlineData("    public void Run()\n    {\n        |\n    }")]
    [InlineData("    exc|")]
    [InlineData("    public void Run()\n    {\n        var text = $\"an interpolated {exc|}\";\n    }")]
    [InlineData("    public void Run()\n    {\n        var text = \"done\"|;\n    }")]
    [InlineData("    public void Run()\n    {\n        var text = \"\"\"a raw string\"\"\"|;\n    }")]
    [InlineData("    public void Run() // a comment after\n    {\n        tr|\n    }")]
    [InlineData("    /// <summary>Runs.</summary>\n    pub|")]
    public async Task Code_interpolations_and_the_rest_are_not(string body) =>
        Assert.False(await CSharpAsync(body));

    [Theory]
    [InlineData("Public Class Service\n    ''' <summary>An exc|</summary>\n    Public Sub Run()\n    End Sub\nEnd Class", true)]
    [InlineData("Public Class Service\n    Public Sub Run()\n        ' a comment about exc|\n    End Sub\nEnd Class", true)]
    [InlineData("Public Class Service\n    Public Sub Run()\n        Dim text = \"an exc|\"\n    End Sub\nEnd Class", true)]
    [InlineData("Public Class Service\n    Public Sub Run()\n        Dim text = $\"an {exc|}\"\n    End Sub\nEnd Class", false)]
    [InlineData("Public Class Service\n    Public Sub Run()\n        Tr|\n    End Sub\nEnd Class", false)]
    public async Task Visual_basic_comments_and_strings_are_too(string code, bool expected) =>
        Assert.Equal(expected, await AtCaretAsync(LanguageNames.VisualBasic, code));
}
