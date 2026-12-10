using System.Collections.Immutable;
using Codalus.Workbench.Localization.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Codalus.LanguageServices.Host.Godot;

/// <summary>
/// GODOT0001's fix (ADR 0121): a <c>res://</c> path that names no file changes to the file of the same name elsewhere in
/// the game, or to the file it names in another case (the analyzer lists them, <see cref="GodotAnalyzer.CandidatesProperty"/>).
/// </summary>
internal sealed class GodotCodeFixes : CodeFixProvider
{
    public static GodotCodeFixes Instance { get; } = new();

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = [GodotAnalyzer.MissingFileId];

    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        if (await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false) is not { } root)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.TryGetValue(GodotAnalyzer.CandidatesProperty, out var candidates) || string.IsNullOrEmpty(candidates)
                || root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true) is not LiteralExpressionSyntax literal)
            {
                continue;
            }

            foreach (var candidate in candidates.Split('\n'))
            {
                var title = Localizer.Format("godot.fix.changePath", "Change to {0}", candidate);
                context.RegisterCodeFix(CodeAction.Create(title, _ =>
                {
                    var replacement = SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(candidate)).WithTriviaFrom(literal);
                    return Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(literal, replacement)));
                }, GodotAnalyzer.MissingFileId + ":" + candidate), diagnostic);
            }
        }
    }
}
