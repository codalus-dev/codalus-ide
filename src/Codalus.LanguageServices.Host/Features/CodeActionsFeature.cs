using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CodeRefactorings;
using Microsoft.CodeAnalysis.Text;
using LspCodeAction = Codalus.LanguageServices.Protocol.CodeAction;
using RoslynCodeAction = Microsoft.CodeAnalysis.CodeActions.CodeAction;
using DiagnosticSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;
using RoslynDiagnostic = Microsoft.CodeAnalysis.Diagnostic;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// The lightbulb: code fixes for the diagnostics in a range and refactorings available there. Actions are listed by
/// title (nested actions flattened as "Parent: Child"); <c>codeAction/resolve</c> runs the chosen one and returns its
/// edits, which the client previews before applying. The last few lists are kept for resolving, like completion, with the
/// editor's indentation the request carried, which what the chosen action writes is formatted with (#830). A listed fix
/// whose provider has a Fix All provider can also be applied to every occurrence in a scope (<c>codalus/fixAll</c>, #829).
/// </summary>
internal sealed class CodeActionsFeature(DiagnosticsService diagnostics, Action<string> log)
{
    private const string FormattingDiagnosticId = "IDE0055";

    private readonly Lock _gate = new();
    // The last few lists, newest last: a preview of Fix All's scopes stays open while the hover's Fix or an AI agent lists
    // actions again, and its fix must still be found then (#829).
    private readonly List<Cached> _lists = [];
    private const int KeptLists = 4;
    private long _nextResultId;

    private sealed record Cached(long ResultId, Document Document, IReadOnlyList<RoslynCodeAction> Actions, IReadOnlyList<FixOrigin?> Origins, FormattingOptions? Options);

    /// <summary>Where a listed fix came from, for Fix All: the provider that offered it and the diagnostic it fixes.</summary>
    private sealed record FixOrigin(CodeFixProvider Provider, RoslynDiagnostic Diagnostic);

    /// <summary>Fix All's scopes, narrowest first, with their names in the protocol.</summary>
    private static readonly (FixAllScope Scope, string Name)[] s_scopes =
    [
        (FixAllScope.ContainingMember, FixAllScopes.ContainingMember),
        (FixAllScope.ContainingType, FixAllScopes.ContainingType),
        (FixAllScope.Document, FixAllScopes.Document),
        (FixAllScope.Project, FixAllScopes.Project),
        (FixAllScope.Solution, FixAllScopes.Solution),
    ];

    /// <summary>Which listed action; for a refactoring with a dialog, the user's answers (ADR 0018).</summary>
    internal sealed record ActionData(long ResultId, int Index)
    {
        public CodeActionChoices? Choices { get; init; }
    }

    public async Task<LspCodeAction[]> ActionsAsync(Document document, TextSpan span, FormattingOptions? options, CancellationToken cancellationToken)
    {
        var fixes = new List<(RoslynCodeAction Action, bool Preferred, FixOrigin Origin)>();
        var refactorings = new List<RoslynCodeAction>();
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);

        // Code fixes for the diagnostics touching the span (a caret: its line).
        var line = text.Lines.GetLineFromPosition(span.Start);
        var lineSpan = span.Length == 0 ? TextSpan.FromBounds(line.Start, line.End) : span;
        var found = await diagnostics.DiagnosticsInSpanAsync(document, lineSpan, cancellationToken).ConfigureAwait(false);
        var providers = ProviderCatalog.CodeFixes(document.Project).ToList();
        // Where the editor's indentation isn't Roslyn's, "Fix formatting" formats with it, as the analyzer measured.
        var formatting = await FormattingFeature.OptionsAsync(document, options, cancellationToken).ConfigureAwait(false) is { } editor
            && !await FormattingFeature.IsRoslynsAsync(document, editor, cancellationToken).ConfigureAwait(false) ? editor : null;
        // Errors first, then the nearest to the caret: fixes are listed once per title, so where two diagnostics on the
        // line offer the same fix, the one under the caret is the one applied (#571).
        foreach (var diagnostic in found.Where(d => !d.IsSuppressed)
            .OrderBy(d => d.Severity == DiagnosticSeverity.Error ? 0 : 1)
            .ThenBy(d => Distance(d.Location.SourceSpan, span)))
        {
            foreach (var provider in providers.Where(p => p.FixableDiagnosticIds.Contains(diagnostic.Id)))
            {
                var context = new CodeFixContext(document, diagnostic, (action, _) =>
                {
                    if (formatting is not null && diagnostic.Id == FormattingDiagnosticId && action.NestedActions.IsDefaultOrEmpty)
                    {
                        var span = diagnostic.Location.SourceSpan;
                        action = RoslynCodeAction.Create(action.Title, ct => FormattingFeature.FormatSpanAsync(document, span, formatting, ct), action.EquivalenceKey);
                    }

                    lock (fixes)
                    {
                        fixes.Add((action, diagnostic.Severity == DiagnosticSeverity.Error, new FixOrigin(provider, diagnostic)));
                    }
                }, cancellationToken);
                await Guard(provider.GetType().Name, () => provider.RegisterCodeFixesAsync(context)).ConfigureAwait(false);
            }
        }

        // Suppress or configure the warnings and suggestions there (M12b): after the fixes, never preferred.
        var configuration = new List<RoslynCodeAction>();
        foreach (var diagnostic in found.Where(d => !d.IsSuppressed).DistinctBy(d => d.Id))
        {
            configuration.AddRange(SuppressionActions.For(document, diagnostic, text));
        }

        // Our refactorings with a dialog (Generate constructor…, Extract interface…, Change signature…), first.
        refactorings.AddRange(await OptionsRefactorings.ForAsync(document, span, cancellationToken).ConfigureAwait(false));

        // Refactorings at the caret or selection.
        foreach (var provider in ProviderCatalog.Refactorings(document.Project.Language))
        {
            var context = new CodeRefactoringContext(document, span, action =>
            {
                lock (refactorings)
                {
                    refactorings.Add(action);
                }
            }, cancellationToken);
            await Guard(provider.GetType().Name, () => provider.ComputeRefactoringsAsync(context)).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var flat = new List<(RoslynCodeAction Action, string Title, string Kind, bool Preferred, FixOrigin? Origin)>();
        foreach (var (action, preferred, origin) in fixes)
        {
            Flatten(action, null, CodeActionKind.QuickFix, preferred, origin, flat);
        }

        foreach (var action in refactorings)
        {
            Flatten(action, null, CodeActionKind.Refactor, false, null, flat);
        }

        foreach (var action in configuration)
        {
            Flatten(action, null, CodeActionKind.Configure, false, null, flat);
        }

        var unique = flat.DistinctBy(a => a.Title).ToList();
        long resultId;
        lock (_gate)
        {
            resultId = ++_nextResultId;
            _lists.Add(new Cached(resultId, document, [.. unique.Select(a => a.Action)], [.. unique.Select(a => a.Origin)], options));
            if (_lists.Count > KeptLists)
            {
                _lists.RemoveAt(0);
            }
        }

        return [.. unique.Select((a, i) => new LspCodeAction(a.Title)
        {
            Kind = a.Kind,
            IsPreferred = a.Preferred ? true : null,
            Data = JsonSerializer.SerializeToElement(new ActionData(resultId, i), CodeActionJsonContext.Default.ActionData),
        })];
    }

    public async Task<LspCodeAction> ResolveAsync(LspCodeAction action, Func<string, int?> versionOf, CancellationToken cancellationToken)
    {
        if (action.Data is not { } data || data.Deserialize(CodeActionJsonContext.Default.ActionData) is not { } key)
        {
            return action;
        }

        if (Find(action) is not var (cached, _))
        {
            return action;
        }

        var solution = cached.Document.Project.Solution;
        Solution? changed;
        if (cached.Actions[key.Index] is OptionsCodeAction withOptions && key.Choices is { } choices)
        {
            changed = await withOptions.ApplyAsync(choices, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var operations = await cached.Actions[key.Index].GetOperationsAsync(cancellationToken).ConfigureAwait(false);
            changed = operations.OfType<ApplyChangesOperation>().LastOrDefault()?.ChangedSolution;
        }

        if (changed is null)
        {
            return action with { Edit = new WorkspaceEdit([]) };
        }

        changed = await FormattingFeature.FormatChangesAsync(solution, changed, cached.Options, cancellationToken).ConfigureAwait(false);

        return action with { Edit = await WorkspaceEdits.ComputeAsync(solution, changed, versionOf, cancellationToken).ConfigureAwait(false) };
    }

    /// <summary>The dialog a listed action needs before it is resolved, or null (<c>codalus/codeActionOptions</c>).</summary>
    public CodeActionOptions? Options(LspCodeAction action) =>
        Find(action) is var (cached, index) && cached.Actions[index] is OptionsCodeAction withOptions ? withOptions.Options : null;

    // ------------------------------------------------------------------ Fix All (#829)

    /// <summary>
    /// The scopes a listed fix can be applied in (<c>codalus/fixAllScopes</c>), narrowest first, or null: not a code fix, its
    /// provider has no Fix All provider, or the fix has no equivalence key (which is how a Fix All provider tells the fix
    /// apart from the provider's others, so the classic IDE offers none without one either).
    /// </summary>
    public FixAllScopesResult? ScopesOf(LspCodeAction action)
    {
        if (Find(action) is not var (cached, index) || Origin(cached, index) is not var (_, _, fixAll))
        {
            return null;
        }

        IEnumerable<FixAllScope> supported;
        try
        {
            supported = [.. fixAll.GetSupportedFixAllScopes()];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log($"{fixAll.GetType().Name} failed: {ex.Message}");
            return null;
        }

        string[] scopes = [.. s_scopes.Where(s => supported.Contains(s.Scope)).Select(s => s.Name)];
        return scopes.Length == 0 ? null : new FixAllScopesResult(scopes);
    }

    /// <summary>
    /// The listed fix applied to every occurrence of its diagnostic in <paramref name="scope"/> (<c>codalus/fixAll</c>):
    /// the documents in the scope are checked first, each file once (a multi-targeted project's file is in every target's
    /// project), with every analyzer whatever the file's size, reporting <paramref name="progress"/> (files checked, of
    /// how many); then the fix's own Fix All provider makes the change. Null: not a fix that has one.
    /// </summary>
    public async Task<WorkspaceEdit?> FixAllAsync(LspCodeAction action, string scope, Func<string, int?> versionOf, Action<int, int>? progress, CancellationToken cancellationToken)
    {
        var named = Array.Find(s_scopes, s => s.Name == scope);
        if (named.Name is null || Find(action) is not var (cached, index) || Origin(cached, index) is not var (origin, key, fixAll))
        {
            return null;
        }

        var document = cached.Document;
        var solution = document.Project.Solution;
        var id = origin.Diagnostic.Id;
        IEnumerable<Document> documents = named.Scope switch
        {
            FixAllScope.Project => document.Project.Documents,
            FixAllScope.Solution => diagnostics.IsMiscellaneous(document.Project.Id)
                ? document.Project.Documents
                : solution.Projects.Where(p => p.Language == document.Project.Language && !diagnostics.IsMiscellaneous(p.Id)).SelectMany(p => p.Documents),
            _ => [document],
        };

        // The document the fix was listed in comes first, so its copy is the one fixed.
        List<Document> toCheck = [.. documents.Prepend(document).Where(d => d.FilePath is not null).DistinctBy(d => d.FilePath, StringComparer.Ordinal)];
        var found = new System.Collections.Concurrent.ConcurrentDictionary<DocumentId, ImmutableArray<RoslynDiagnostic>>();
        var done = 0;
        progress?.Invoke(0, toCheck.Count);
        await Parallel.ForEachAsync(toCheck, new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, async (each, ct) =>
        {
            var all = await diagnostics.DiagnosticsInSpanAsync(each, null, ct, anySize: true).ConfigureAwait(false);
            // Each occurrence once: a project that enforces code style in build references the SDK's code-style
            // analyzers, which report the IDE's rules again, and Roslyn's fixer fails on a node it already fixed.
            var matching = all
                .Where(d => d.Id == id && !d.IsSuppressed && d.Location.IsInSource && Paths.Comparer.Equals(d.Location.SourceTree?.FilePath, each.FilePath))
                .DistinctBy(d => d.Location.SourceSpan)
                .ToImmutableArray();
            if (!matching.IsEmpty)
            {
                found[each.Id] = matching;
            }

            progress?.Invoke(Interlocked.Increment(ref done), toCheck.Count);
        }).ConfigureAwait(false);

        if (found.IsEmpty)
        {
            return new WorkspaceEdit([]);
        }

        try
        {
            return await FixFoundAsync(document, origin, key, fixAll, named.Scope, found, cached.Options, versionOf, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // Said in the preview; the stack, in the Language Services channel, for the issue it becomes.
            log($"Fix All of {id} ({origin.Provider.GetType().Name}, {scope}) failed: {ex}");
            throw;
        }
    }

    private static async Task<WorkspaceEdit> FixFoundAsync(Document document, FixOrigin origin, string key, FixAllProvider fixAll, FixAllScope scope,
        System.Collections.Concurrent.ConcurrentDictionary<DocumentId, ImmutableArray<RoslynDiagnostic>> found, FormattingOptions? options, Func<string, int?> versionOf,
        CancellationToken cancellationToken)
    {
        var solution = document.Project.Solution;
        var id = origin.Diagnostic.Id;
        var context = scope is FixAllScope.ContainingMember or FixAllScope.ContainingType
            ? new FixAllContext(document, origin.Diagnostic.Location.SourceSpan, origin.Provider, scope, key, [id], new FoundDiagnostics(found), cancellationToken)
            : new FixAllContext(document, origin.Provider, scope, key, [id], new FoundDiagnostics(found), cancellationToken);
        var fix = await fixAll.GetFixAsync(context).ConfigureAwait(false);
        if (fix is null)
        {
            return new WorkspaceEdit([]);
        }

        var operations = await fix.GetOperationsAsync(cancellationToken).ConfigureAwait(false);
        if (operations.OfType<ApplyChangesOperation>().LastOrDefault()?.ChangedSolution is not { } changed)
        {
            return new WorkspaceEdit([]);
        }

        // Written with the editor's indentation where the .editorconfig doesn't set it, as one fix is (#830).
        changed = await FormattingFeature.FormatChangesAsync(solution, changed, options, cancellationToken).ConfigureAwait(false);
        return await WorkspaceEdits.ComputeAsync(solution, changed, versionOf, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The listed action <paramref name="action"/> names, in the last list, or null.</summary>
    private (Cached Cached, int Index)? Find(LspCodeAction action)
    {
        if (action.Data is not { } data || data.Deserialize(CodeActionJsonContext.Default.ActionData) is not { } key)
        {
            return null;
        }

        lock (_gate)
        {
            return _lists.Find(l => l.ResultId == key.ResultId) is { } cached && key.Index < cached.Actions.Count ? (cached, key.Index) : null;
        }
    }

    /// <summary>A listed fix's origin, equivalence key and Fix All provider, when it has all three.</summary>
    private (FixOrigin Origin, string Key, FixAllProvider FixAll)? Origin(Cached cached, int index)
    {
        if (cached.Origins[index] is not { } origin || cached.Actions[index].EquivalenceKey is not { } key)
        {
            return null;
        }

        try
        {
            return origin.Provider.GetFixAllProvider() is { } fixAll ? (origin, key, fixAll) : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log($"{origin.Provider.GetType().Name} failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>The diagnostics Fix All found in its scope, by document (each file once).</summary>
    private sealed class FoundDiagnostics(System.Collections.Concurrent.ConcurrentDictionary<DocumentId, ImmutableArray<RoslynDiagnostic>> found) : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<RoslynDiagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<RoslynDiagnostic>>(found.TryGetValue(document.Id, out var diagnostics) ? diagnostics : []);

        public override Task<IEnumerable<RoslynDiagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<RoslynDiagnostic>>([]);

        public override Task<IEnumerable<RoslynDiagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<RoslynDiagnostic>>([.. project.DocumentIds.SelectMany(d => found.TryGetValue(d, out var diagnostics) ? diagnostics : [])]);
    }

    /// <summary>How far a diagnostic is from the caret or selection: 0 when they touch.</summary>
    private static int Distance(TextSpan diagnostic, TextSpan span) =>
        diagnostic.End < span.Start ? span.Start - diagnostic.End
        : diagnostic.Start > span.End ? diagnostic.Start - span.End
        : 0;

    private static void Flatten(RoslynCodeAction action, string? parent, string kind, bool preferred, FixOrigin? origin, List<(RoslynCodeAction, string, string, bool, FixOrigin?)> into)
    {
        var title = parent is null ? action.Title : parent + ": " + action.Title;
        if (action.NestedActions.IsDefaultOrEmpty)
        {
            into.Add((action, title, kind, preferred, origin));
            return;
        }

        foreach (var nested in action.NestedActions)
        {
            Flatten(nested, title, kind, preferred, origin, into);
        }
    }

    private async Task Guard(string provider, Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log($"{provider} failed: {ex.Message}");
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CodeActionsFeature.ActionData))]
internal sealed partial class CodeActionJsonContext : JsonSerializerContext;
