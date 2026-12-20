using System.Reflection;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Codalus.Analyzers.Tests;

/// <summary>
/// A start that can't go ahead because a runtime is missing (in WSL, or a local project's) has said so already, with what
/// to do, when <c>LaunchPlanAsync</c> throws <c>RunNotStartedException</c>. That's an <c>InvalidOperationException</c>, so
/// each start in the shell that reports a failed start as an error catches it first: otherwise the user gets
/// "Could not start App: …" next to the offer (profiling, a Windows app's framework, a folder's launch configuration).
/// </summary>
public sealed class LaunchFailureTests
{
    private static readonly string s_root = typeof(LaunchFailureTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "CodalusRepoRoot").Value!;

    [Fact]
    public void Every_start_that_reports_its_failure_lets_an_offer_already_made_through()
    {
        var shell = Path.Combine(s_root, "src", "Codalus.Shell");
        var starts = 0;
        var wrong = new List<string>();
        foreach (var file in Directory.EnumerateFiles(shell, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file, cancellationToken: TestContext.Current.CancellationToken);
            foreach (var call in tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(i => i.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "LaunchPlanAsync" }))
            {
                starts++;
                if (Handler(call) is { } handler)
                {
                    wrong.Add($"{Path.GetRelativePath(s_root, file)}:{handler.GetLocation().GetLineSpan().StartLinePosition.Line + 1}");
                }
            }
        }

        Assert.True(starts >= 8, $"Found {starts} calls of LaunchPlanAsync: the test no longer reads the shell's starts.");
        Assert.True(wrong.Count == 0, "These catches report a start that has already said why it didn't start; catch RunNotStartedException before them: " + string.Join(", ", wrong));
    }

    /// <summary>The catch that would report the call's <c>RunNotStartedException</c> as an error; null when one before it lets it through.</summary>
    private static CatchClauseSyntax? Handler(InvocationExpressionSyntax call)
    {
        foreach (var node in call.Ancestors())
        {
            if (node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax)
            {
                return null; // its caller handles it
            }

            if (node is not TryStatementSyntax @try || !@try.Block.Span.Contains(call.Span))
            {
                continue;
            }

            foreach (var clause in @try.Catches)
            {
                var type = clause.Declaration?.Type.ToString();
                if (type == "RunNotStartedException")
                {
                    return null;
                }

                var filter = clause.Filter?.FilterExpression.ToString() ?? string.Empty;
                if (type is null or "Exception" or "System.Exception" && (filter.Length == 0 || filter.Contains("InvalidOperationException", StringComparison.Ordinal) || filter.Contains(" is not ", StringComparison.Ordinal))
                    || type is "InvalidOperationException" or "System.InvalidOperationException")
                {
                    return clause;
                }
            }
        }

        return null;
    }
}
