using System.Collections.Immutable;
using Codalus.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Codalus.LanguageServices.Host.Features;

/// <summary>
/// <c>codalus/codeMap</c> (M78a): the nodes and links of code maps, the dependency graphs the classic IDE's Code Map draws,
/// for C# and Visual Basic alike (symbols, semantic models and operations, no language's syntax).
/// <list type="bullet">
/// <item>Nodes: assemblies (the solution's projects and the external assemblies they use), namespaces (flat: each is a
/// group of its assembly), types (nested types in their containing type) and members. Ids are stable (the assembly's
/// name, then <c>|</c> and the namespace's or symbol's documentation comment id), so a saved map expands again.</item>
/// <item>Links: <c>Calls</c> (invocations and object creations), <c>InheritsFrom</c> and <c>Implements</c> (base lists),
/// <c>References</c> (every other use of a type or member: signatures, attributes, property and field access, typeof,
/// casts and patterns; a property accessor's call counts as a reference to the property), and between assemblies their
/// references. A link's target is the finest symbol used, with its ancestor path, so the shell draws it to the deepest
/// node the map shows; what's outside the solution is its assembly (or, for <c>related</c>, its type).</item>
/// </list>
/// </summary>
internal static class CodeMapFeature
{
    private const string AssemblyCategory = "Assembly";
    private const string NamespaceCategory = "Namespace";
    private const string CallsCategory = "Calls";
    private const string InheritsFromCategory = "InheritsFrom";
    private const string ImplementsCategory = "Implements";
    private const string ReferencesCategory = "References";

    /// <summary>The label of the global namespace (as Code Metrics names it).</summary>
    private const string GlobalNamespaceLabel = "(global)";

    private static readonly CodeMapResult s_empty = new([], []);

    private static readonly SymbolDisplayFormat s_label = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    /// <summary>How far a link or node goes into what's outside the solution: its assembly, or down to its type.</summary>
    private enum ExternalDepth
    {
        Assembly,
        Type,
    }

    private readonly record struct Use(ISymbol Target, string Category);

    private readonly record struct Target(string Id, string[] Path, ISymbol? Symbol, bool External);

    public static async Task<CodeMapResult> MapAsync(Solution solution, CodeMapParams p, CancellationToken cancellationToken)
    {
        var map = new Map(solution, cancellationToken);
        return p.Request switch
        {
            CodeMapParams.Solution => await map.SolutionAsync().ConfigureAwait(false),
            CodeMapParams.Expand when p.NodeId is { Length: > 0 } id => await map.ExpandAsync(id).ConfigureAwait(false),
            CodeMapParams.SymbolsRequest when p.Symbols is { Length: > 0 } symbols => await map.SymbolsAsync(symbols).ConfigureAwait(false),
            CodeMapParams.Related when p.NodeId is { Length: > 0 } id && p.Relation is { Length: > 0 } relation => await map.RelatedAsync(id, relation).ConfigureAwait(false),
            _ => s_empty,
        };
    }

    /// <summary>One request: the solution's projects by assembly name, their compilations, and the nodes and links found.</summary>
    private sealed class Map
    {
        private readonly Solution _solution;
        private readonly CancellationToken _cancellationToken;
        private readonly Dictionary<string, Project> _projects = new(StringComparer.Ordinal);
        private readonly Dictionary<ProjectId, Compilation?> _compilations = [];
        private readonly Dictionary<string, CodeMapNode> _nodes = new(StringComparer.Ordinal);
        private readonly List<string> _order = [];
        private readonly Dictionary<(string Assembly, string Id), ISymbol?> _sources = [];
        private readonly Dictionary<(string Source, string Target, string Category), (string[] Path, int Count)> _links = [];

        public Map(Solution solution, CancellationToken cancellationToken)
        {
            _solution = solution;
            _cancellationToken = cancellationToken;

            // The C# and Visual Basic projects, the first of each assembly (a multi-targeted project loads once per framework).
            foreach (var project in solution.Projects)
            {
                if (project.Language is LanguageNames.CSharp or LanguageNames.VisualBasic && !WorkspaceManager.IsMiscellaneous(project)
                    && project.AssemblyName is { Length: > 0 } name)
                {
                    _projects.TryAdd(name, project);
                }
            }
        }

        // ------------------------------------------------------------------ requests

        public async Task<CodeMapResult> SolutionAsync()
        {
            foreach (var (name, project) in _projects.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                AddNode(ProjectNode(name, project));
            }

            foreach (var (name, project) in _projects.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var reference in project.ProjectReferences)
                {
                    if (_solution.GetProject(reference.ProjectId)?.AssemblyName is { } referenced && referenced != name && _projects.ContainsKey(referenced))
                    {
                        _links[(name, referenced, ReferencesCategory)] = ([referenced], 1);
                    }
                }

                if (await CompilationAsync(project).ConfigureAwait(false) is not { } compilation)
                {
                    continue;
                }

                // The assemblies the code uses (binding every body: what the compiler would keep as references).
                foreach (var reference in compilation.GetUsedAssemblyReferences(_cancellationToken))
                {
                    if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly || assembly.Identity.Name is not { Length: > 0 } used || used == name)
                    {
                        continue;
                    }

                    if (!_projects.ContainsKey(used))
                    {
                        AddNode(ExternalAssemblyNode(used));
                    }

                    _links[(name, used, ReferencesCategory)] = ([used], 1);
                }
            }

            return Result();
        }

        public async Task<CodeMapResult> ExpandAsync(string id)
        {
            switch (await ResolveAsync(id).ConfigureAwait(false))
            {
                case (Project project, null):
                    if (await CompilationAsync(project).ConfigureAwait(false) is not { } compilation)
                    {
                        break;
                    }

                    foreach (var ns in Namespaces(compilation.Assembly.GlobalNamespace).Where(n => ListedTypes(n, compilation.Assembly).Any()).OrderBy(NamespaceName, StringComparer.Ordinal))
                    {
                        await AddChildAsync(ns, ExternalDepth.Assembly).ConfigureAwait(false);
                    }

                    break;
                case (Project project, INamespaceSymbol ns):
                    if (await CompilationAsync(project).ConfigureAwait(false) is { } owner)
                    {
                        foreach (var type in Sorted(ListedTypes(ns, owner.Assembly)))
                        {
                            await AddChildAsync(type, ExternalDepth.Assembly).ConfigureAwait(false);
                        }
                    }

                    break;
                case (Project, INamedTypeSymbol type):
                    foreach (var child in Sorted(Children(type)))
                    {
                        await AddChildAsync(child, ExternalDepth.Assembly).ConfigureAwait(false);
                    }

                    break;
            }

            return Result();
        }

        public async Task<CodeMapResult> SymbolsAsync(CodeMapSymbol[] symbols)
        {
            var found = new List<ISymbol>();
            foreach (var at in symbols)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (at?.TextDocument?.Uri is not { } uri
                    || await WorkspaceManager.FindDocumentAsync(_solution, uri, _cancellationToken).ConfigureAwait(false) is not { } document
                    || WorkspaceManager.IsMiscellaneous(document.Project)
                    || await document.GetSemanticModelAsync(_cancellationToken).ConfigureAwait(false) is not { } model
                    || await document.GetSyntaxRootAsync(_cancellationToken).ConfigureAwait(false) is not { } root)
                {
                    continue;
                }

                var text = await document.GetTextAsync(_cancellationToken).ConfigureAwait(false);
                var position = at.Position is null or { Line: 0, Character: 0 } ? -1 : Positions.ToOffset(text, at.Position);
                var symbol = position < 0 ? null : ProgramAt(model, position) ?? MapSymbol(await NavigationFeature.SymbolAtAsync(document, position, _cancellationToken).ConfigureAwait(false));
                if (symbol is null && position >= 0)
                {
                    // Between tokens: the member or type around the position.
                    symbol = MapSymbol(model.GetEnclosingSymbol(position, _cancellationToken));
                }

                if (symbol is null or INamespaceSymbol)
                {
                    // Outside any type (or the whole file): the file's types.
                    found.AddRange(root.DescendantNodes(n => model.GetDeclaredSymbol(n, _cancellationToken) is not INamedTypeSymbol)
                        .Select(n => model.GetDeclaredSymbol(n, _cancellationToken)).OfType<INamedTypeSymbol>().Where(IsListedType));
                    if (model.GetDeclaredSymbol(root, _cancellationToken) is IMethodSymbol { ContainingType: { } program } && IsTopLevelProgram(program))
                    {
                        // A file of top-level statements declares no type: they are Program's (QA of M78a: Show on Code
                        // Map from the file, or from Class View's Program, added nothing).
                        found.Add(program);
                    }

                    continue;
                }

                found.Add(symbol);
            }

            foreach (var symbol in found.Distinct(SymbolEqualityComparer.Default).Cast<ISymbol>())
            {
                if (await TargetOfAsync(symbol, ExternalDepth.Type).ConfigureAwait(false) is not { } target)
                {
                    continue;
                }

                await AddPathAsync(target.Path, target.Symbol ?? symbol).ConfigureAwait(false);
                if (!target.External)
                {
                    await AddLinksFromAsync(target, target.Symbol ?? symbol, ExternalDepth.Assembly, null).ConfigureAwait(false);
                }
            }

            return Result();
        }

        public async Task<CodeMapResult> RelatedAsync(string id, string relation)
        {
            if (await ResolveAsync(id).ConfigureAwait(false) is not (_, { } symbol and not INamespaceSymbol)
                || await TargetOfAsync(symbol, ExternalDepth.Type).ConfigureAwait(false) is not { } self)
            {
                return s_empty;
            }

            var projects = _projects.Values.ToImmutableHashSet();
            switch (relation)
            {
                case CodeMapParams.Calls:
                    await AddPathAsync(self.Path, symbol).ConfigureAwait(false);
                    if (!self.External)
                    {
                        await AddLinksFromAsync(self, symbol, ExternalDepth.Type, CallsCategory).ConfigureAwait(false);
                    }

                    break;
                case CodeMapParams.Callers:
                    await AddPathAsync(self.Path, symbol).ConfigureAwait(false);
                    foreach (var caller in await SymbolFinder.FindCallersAsync(symbol, _solution, _cancellationToken).ConfigureAwait(false))
                    {
                        if (MapSymbol(caller.CallingSymbol) is { } from && _projects.ContainsKey(from.ContainingAssembly?.Name ?? string.Empty)
                            && await AddRelatedAsync(from).ConfigureAwait(false) is { } source)
                        {
                            Link(source, self, symbol is IMethodSymbol ? CallsCategory : ReferencesCategory, Math.Max(1, caller.Locations.Count()));
                        }
                    }

                    break;
                case CodeMapParams.References:
                    await AddPathAsync(self.Path, symbol).ConfigureAwait(false);
                    await AddReferencesAsync(symbol, self).ConfigureAwait(false);
                    break;
                case CodeMapParams.Base:
                    await AddPathAsync(self.Path, symbol).ConfigureAwait(false);
                    await AddBasesAsync(symbol, self).ConfigureAwait(false);
                    break;
                case CodeMapParams.Derived:
                    await AddPathAsync(self.Path, symbol).ConfigureAwait(false);
                    await AddDerivedAsync(symbol, projects).ConfigureAwait(false);
                    break;
                case CodeMapParams.Fields when symbol is INamedTypeSymbol type:
                    await AddPathAsync(self.Path, symbol).ConfigureAwait(false);
                    if (!self.External)
                    {
                        foreach (var field in Sorted(Children(type).OfType<IFieldSymbol>()))
                        {
                            await AddRelatedAsync(field).ConfigureAwait(false);
                        }
                    }

                    break;
                case CodeMapParams.Members when symbol is INamedTypeSymbol type:
                    await AddPathAsync(self.Path, symbol).ConfigureAwait(false);
                    if (!self.External)
                    {
                        foreach (var child in Sorted(Children(type)))
                        {
                            await AddChildAsync(child, ExternalDepth.Assembly).ConfigureAwait(false);
                        }
                    }

                    break;
                case CodeMapParams.ContainingType when symbol.ContainingType is { } containing:
                    await AddRelatedAsync(containing).ConfigureAwait(false);
                    break;
            }

            return Result();
        }

        // ------------------------------------------------------------------ relations

        /// <summary>A related symbol's node and its ancestors; its target (null when it isn't something a map shows).</summary>
        private async Task<Target?> AddRelatedAsync(ISymbol symbol)
        {
            if (await TargetOfAsync(symbol, ExternalDepth.Type).ConfigureAwait(false) is not { } target)
            {
                return null;
            }

            await AddPathAsync(target.Path, target.Symbol ?? symbol).ConfigureAwait(false);
            return target;
        }

        private async Task AddReferencesAsync(ISymbol symbol, Target self)
        {
            foreach (var referenced in await SymbolFinder.FindReferencesAsync(symbol, _solution, _cancellationToken).ConfigureAwait(false))
            {
                foreach (var location in referenced.Locations)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    if (location.IsImplicit || !_projects.ContainsKey(location.Document.Project.AssemblyName ?? string.Empty)
                        || await location.Document.GetSemanticModelAsync(_cancellationToken).ConfigureAwait(false) is not { } model)
                    {
                        continue;
                    }

                    var span = location.Location.SourceSpan;
                    if (Referencing(model, span) is not { } from
                        || await AddRelatedAsync(from).ConfigureAwait(false) is not { } source)
                    {
                        continue;
                    }

                    Link(source, self, ReferenceCategory(model, span, from, symbol), 1);
                }
            }
        }

        /// <summary>
        /// The member (or type, for a base list or an attribute) whose declaration holds a reference: a signature's types
        /// count for their member, which the semantic model's enclosing symbol would give as the type.
        /// </summary>
        private ISymbol? Referencing(SemanticModel model, TextSpan span)
        {
            var root = model.SyntaxTree.GetRoot(_cancellationToken);
            for (var node = root.FindNode(span, getInnermostNodeForTie: true); node is not null; node = node.Parent)
            {
                if (MapSymbol(model.GetDeclaredSymbol(node, _cancellationToken)) is { } declared and not INamespaceSymbol)
                {
                    return declared;
                }

                // A field's type is beside its declarators, not in them.
                foreach (var child in node.ChildNodes())
                {
                    if (MapSymbol(model.GetDeclaredSymbol(child, _cancellationToken)) is { } beside and (IFieldSymbol or IEventSymbol))
                    {
                        return beside;
                    }
                }
            }

            return MapSymbol(model.GetEnclosingSymbol(span.Start, _cancellationToken));
        }

        /// <summary>How a reference uses its symbol: a call, a base list's, or any other reference.</summary>
        private string ReferenceCategory(SemanticModel model, TextSpan span, ISymbol from, ISymbol symbol)
        {
            if (from is INamedTypeSymbol type && symbol is INamedTypeSymbol referenced)
            {
                if (SymbolEqualityComparer.Default.Equals(type.BaseType?.OriginalDefinition, referenced))
                {
                    return InheritsFromCategory;
                }

                if (type.Interfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, referenced)))
                {
                    return type.TypeKind == TypeKind.Interface ? InheritsFromCategory : ImplementsCategory;
                }
            }

            if (symbol is IMethodSymbol && model.SyntaxTree.GetRoot(_cancellationToken).FindNode(span, getInnermostNodeForTie: true) is { } node)
            {
                for (var operation = model.GetOperation(node, _cancellationToken); operation is not null; operation = operation.Parent)
                {
                    if (operation is IInvocationOperation or IObjectCreationOperation)
                    {
                        return CallsCategory;
                    }

                    if (operation is IBlockOperation or IExpressionStatementOperation or IVariableDeclaratorOperation)
                    {
                        break;
                    }
                }
            }

            return ReferencesCategory;
        }

        private async Task AddBasesAsync(ISymbol symbol, Target self)
        {
            if (symbol is INamedTypeSymbol type)
            {
                // The whole hierarchy above: base classes up to (not) object, and every interface, each linked to its own base.
                var queue = new Queue<(INamedTypeSymbol Type, Target Target)>([(type, self)]);
                var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { type };
                while (queue.TryDequeue(out var at))
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    var bases = new List<(INamedTypeSymbol Base, string Category)>();
                    if (at.Type.BaseType is { } baseType && !IsImplicitBase(baseType))
                    {
                        bases.Add((baseType.OriginalDefinition, InheritsFromCategory));
                    }

                    bases.AddRange(at.Type.Interfaces.Select(i => (i.OriginalDefinition, at.Type.TypeKind == TypeKind.Interface ? InheritsFromCategory : ImplementsCategory)));
                    foreach (var (baseSymbol, category) in bases)
                    {
                        if (await AddRelatedAsync(baseSymbol).ConfigureAwait(false) is not { } target)
                        {
                            continue;
                        }

                        Link(at.Target, target, category, 1);
                        if (seen.Add(baseSymbol))
                        {
                            queue.Enqueue((baseSymbol, target));
                        }
                    }
                }

                return;
            }

            // A member: what it overrides and the interface members it implements.
            var overridden = symbol switch
            {
                IMethodSymbol method => method.OverriddenMethod,
                IPropertySymbol property => property.OverriddenProperty,
                IEventSymbol e => (ISymbol?)e.OverriddenEvent,
                _ => null,
            };
            if (overridden is not null && await AddRelatedAsync(overridden.OriginalDefinition).ConfigureAwait(false) is { } overriddenTarget)
            {
                Link(self, overriddenTarget, InheritsFromCategory, 1);
            }

            if (symbol.ContainingType is { } containing)
            {
                foreach (var member in containing.AllInterfaces.SelectMany(i => i.GetMembers()))
                {
                    if (SymbolEqualityComparer.Default.Equals(containing.FindImplementationForInterfaceMember(member)?.OriginalDefinition, symbol)
                        && await AddRelatedAsync(member.OriginalDefinition).ConfigureAwait(false) is { } implemented)
                    {
                        Link(self, implemented, ImplementsCategory, 1);
                    }
                }
            }
        }

        private async Task AddDerivedAsync(ISymbol symbol, ImmutableHashSet<Project> projects)
        {
            var found = new List<ISymbol>();
            if (symbol is INamedTypeSymbol type)
            {
                if (type.TypeKind == TypeKind.Interface)
                {
                    found.AddRange(await SymbolFinder.FindDerivedInterfacesAsync(type, _solution, transitive: true, projects, _cancellationToken).ConfigureAwait(false));
                    found.AddRange(await SymbolFinder.FindImplementationsAsync(type, _solution, transitive: true, projects, _cancellationToken).ConfigureAwait(false));
                }
                else
                {
                    found.AddRange(await SymbolFinder.FindDerivedClassesAsync(type, _solution, transitive: true, projects, _cancellationToken).ConfigureAwait(false));
                }
            }
            else
            {
                found.AddRange(await SymbolFinder.FindOverridesAsync(symbol, _solution, projects, _cancellationToken).ConfigureAwait(false));
                found.AddRange(await SymbolFinder.FindImplementationsAsync(symbol, _solution, projects, _cancellationToken).ConfigureAwait(false));
            }

            // Each one linked to what it derives from directly, among the symbol and the others found.
            var all = new HashSet<ISymbol>(found.Select(f => f.OriginalDefinition), SymbolEqualityComparer.Default) { symbol };
            foreach (var derived in found.Select(f => f.OriginalDefinition).Distinct(SymbolEqualityComparer.Default).Cast<ISymbol>())
            {
                if (await AddRelatedAsync(derived).ConfigureAwait(false) is not { } source)
                {
                    continue;
                }

                foreach (var (baseSymbol, category) in DirectBases(derived))
                {
                    if (all.Contains(baseSymbol) && await TargetOfAsync(baseSymbol, ExternalDepth.Type).ConfigureAwait(false) is { } target)
                    {
                        Link(source, target, category, 1);
                    }
                }
            }
        }

        private static IEnumerable<(ISymbol Base, string Category)> DirectBases(ISymbol symbol)
        {
            switch (symbol)
            {
                case INamedTypeSymbol type:
                    if (type.BaseType is { } baseType)
                    {
                        yield return (baseType.OriginalDefinition, InheritsFromCategory);
                    }

                    foreach (var i in type.Interfaces)
                    {
                        yield return (i.OriginalDefinition, type.TypeKind == TypeKind.Interface ? InheritsFromCategory : ImplementsCategory);
                    }

                    break;
                case IMethodSymbol { OverriddenMethod: { } overridden }:
                    yield return (overridden.OriginalDefinition, InheritsFromCategory);
                    break;
                case IPropertySymbol { OverriddenProperty: { } overridden }:
                    yield return (overridden.OriginalDefinition, InheritsFromCategory);
                    break;
                case IEventSymbol { OverriddenEvent: { } overridden }:
                    yield return (overridden.OriginalDefinition, InheritsFromCategory);
                    break;
            }

            if (symbol is not INamedTypeSymbol && symbol.ContainingType is { } containing)
            {
                foreach (var member in containing.AllInterfaces.SelectMany(i => i.GetMembers()))
                {
                    if (SymbolEqualityComparer.Default.Equals(containing.FindImplementationForInterfaceMember(member)?.OriginalDefinition, symbol))
                    {
                        yield return (member.OriginalDefinition, ImplementsCategory);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ nodes and links

        /// <summary>A child of an expanded node: its node, and the links from it (everything inside it rolled up into it).</summary>
        private async Task AddChildAsync(ISymbol symbol, ExternalDepth depth)
        {
            if (await TargetOfAsync(symbol, depth).ConfigureAwait(false) is not { } target)
            {
                return;
            }

            AddNode(await NodeAsync(target.Path[^1], symbol).ConfigureAwait(false));
            await AddLinksFromAsync(target, symbol, depth, null).ConfigureAwait(false);
        }

        /// <summary>The links from a node: the uses of everything declared inside it, by target and category.</summary>
        private async Task AddLinksFromAsync(Target source, ISymbol symbol, ExternalDepth depth, string? only)
        {
            var uses = new List<Use>();
            await CollectAsync(symbol, uses).ConfigureAwait(false);
            foreach (var use in uses)
            {
                if ((only is null || use.Category == only) && await TargetOfAsync(use.Target, depth).ConfigureAwait(false) is { } target)
                {
                    if (only is not null)
                    {
                        await AddPathAsync(target.Path, target.Symbol).ConfigureAwait(false);
                    }

                    Link(source, target, use.Category, 1);
                }
            }
        }

        /// <summary>
        /// A link, added to those already found: none from a node to itself, its descendants or its ancestors.
        /// </summary>
        private void Link(Target source, Target target, string category, int count)
        {
            if (target.Path.Contains(source.Id, StringComparer.Ordinal) || source.Path.Contains(target.Id, StringComparer.Ordinal))
            {
                return;
            }

            var key = (source.Id, target.Id, category);
            _links[key] = _links.TryGetValue(key, out var found) ? (found.Path, found.Count + count) : (target.Path, count);
        }

        /// <summary>The nodes of a target's path (its ancestors and itself), those of the solution and those outside it.</summary>
        private async Task AddPathAsync(string[] path, ISymbol? symbol)
        {
            var chain = new List<ISymbol?>();
            for (var at = symbol; at is not null && chain.Count < path.Length; at = Container(at))
            {
                chain.Add(at);
            }

            chain.Reverse();
            for (var k = 0; k < path.Length; k++)
            {
                if (_nodes.ContainsKey(path[k]))
                {
                    continue;
                }

                // The path and the symbol's chain end together; the assembly comes first, without a symbol.
                var index = k - (path.Length - chain.Count);
                AddNode(await NodeAsync(path[k], index >= 0 && index < chain.Count ? chain[index] : null).ConfigureAwait(false));
            }
        }

        /// <summary>A symbol's container on a map: a member's or nested type's type, a type's namespace, nothing above that.</summary>
        private static ISymbol? Container(ISymbol symbol) => symbol switch
        {
            INamespaceSymbol => null,
            { ContainingType: { } type } => type,
            _ => symbol.ContainingNamespace,
        };

        private void AddNode(CodeMapNode node)
        {
            if (_nodes.TryAdd(node.Id, node))
            {
                _order.Add(node.Id);
            }
        }

        private CodeMapResult Result() => new(
            [.. _order.Select(id => _nodes[id])],
            [.. _links.OrderBy(l => l.Key.Source, StringComparer.Ordinal).ThenBy(l => l.Key.Target, StringComparer.Ordinal).ThenBy(l => l.Key.Category, StringComparer.Ordinal)
                .Select(l => new CodeMapLink(l.Key.Source, l.Key.Target, l.Key.Category, l.Value.Path, l.Value.Count))]);

        private async Task<CodeMapNode> NodeAsync(string id, ISymbol? symbol)
        {
            var separator = id.IndexOf('|', StringComparison.Ordinal);
            var assembly = separator < 0 ? id : id[..separator];
            var inSolution = _projects.TryGetValue(assembly, out var project);
            if (separator < 0)
            {
                return inSolution ? ProjectNode(assembly, project!) : ExternalAssemblyNode(assembly);
            }

            if (symbol is INamespaceSymbol || id.AsSpan(separator + 1).StartsWith("N:", StringComparison.Ordinal))
            {
                var name = id[(separator + 3)..];
                return new CodeMapNode(id, name.Length == 0 ? GlobalNamespaceLabel : name, NamespaceCategory, assembly, inSolution, null, null, null, !inSolution);
            }

            var parent = symbol is null ? null : await TargetOfAsync(symbol, inSolution ? ExternalDepth.Assembly : ExternalDepth.Type).ConfigureAwait(false) is { Path.Length: > 1 } target ? target.Path[^2] : null;
            var (uri, range) = symbol is null || !inSolution ? (null, null) : await SourceAsync(symbol).ConfigureAwait(false);
            var hasChildren = inSolution && symbol is INamedTypeSymbol type && Children(type).Any();
            return new CodeMapNode(
                id,
                symbol?.ToDisplayString(s_label) ?? id[(separator + 1)..],
                symbol is null ? string.Empty : Category(symbol),
                parent,
                hasChildren,
                uri,
                range,
                symbol is null ? null : Accessibility(symbol.DeclaredAccessibility),
                !inSolution);
        }

        private static CodeMapNode ProjectNode(string name, Project project) =>
            new(name, name, AssemblyCategory, null, true, project.FilePath is { Length: > 0 } path ? DocumentUris.FromPath(path) : null, null, null, false);

        private static CodeMapNode ExternalAssemblyNode(string name) => new(name, name, AssemblyCategory, null, false, null, null, null, true);

        private async Task<(string? Uri, Protocol.Range? Range)> SourceAsync(ISymbol symbol)
        {
            if (symbol.Locations.FirstOrDefault(l => l.IsInSource && l.SourceTree is not null) is not { } location)
            {
                return (null, null);
            }

            var tree = location.SourceTree!;
            var document = _solution.GetDocument(tree);
            if (document is null && tree.FilePath is { Length: > 0 } && !File.Exists(tree.FilePath))
            {
                document = await WorkspaceManager.FindGeneratedAsync(_solution, tree, _cancellationToken).ConfigureAwait(false);
            }

            var uri = document is not null ? WorkspaceManager.UriOf(document) : tree.FilePath is { Length: > 0 } path ? DocumentUris.FromPath(path) : null;
            return (uri, Positions.ToRange(location.GetLineSpan().Span));
        }

        // ------------------------------------------------------------------ ids and targets

        /// <summary>
        /// A symbol as a map's node: its id and the path of ids from its assembly down to it. Outside the solution, the
        /// path ends at the assembly or at the type, by <paramref name="depth"/>. Null for what no map shows (locals,
        /// lambdas, anonymous types, errors).
        /// </summary>
        private async Task<Target?> TargetOfAsync(ISymbol symbol, ExternalDepth depth)
        {
            if (MapSymbol(symbol) is not { } mapped)
            {
                return null;
            }

            if (mapped is INamespaceSymbol ns)
            {
                // An assembly's namespace is that assembly's; a merged one, the first project's that declares types in it.
                if (ns.ContainingAssembly?.Name is { } owner && _projects.ContainsKey(owner))
                {
                    var ownId = NamespaceId(owner, ns);
                    return new Target(ownId, [owner, ownId], ns, false);
                }

                foreach (var (name, project) in _projects)
                {
                    if (await CompilationAsync(project).ConfigureAwait(false) is { } compilation
                        && FindNamespace(compilation.Assembly.GlobalNamespace, NamespaceName(ns)) is { } own && ListedTypes(own, compilation.Assembly).Any())
                    {
                        var id = NamespaceId(name, ns);
                        return new Target(id, [name, id], own, false);
                    }
                }

                return null;
            }

            if (mapped.ContainingAssembly?.Name is not { Length: > 0 } assembly)
            {
                return null;
            }

            var external = !_projects.ContainsKey(assembly);
            if (external && depth == ExternalDepth.Assembly)
            {
                return new Target(assembly, [assembly], null, true);
            }

            // A project's symbol another language's project sees as metadata (its reference is the project's skeleton): the source's.
            if (!external && !mapped.Locations.Any(l => l.IsInSource) && await SourceSymbolAsync(assembly, mapped).ConfigureAwait(false) is { } source)
            {
                mapped = source;
            }

            // Outside the solution a member is its type; inside, a member the compiler declares (a default constructor, the
            // entry point of top-level statements) too.
            if ((external || mapped.IsImplicitlyDeclared || mapped.Name == WellKnownMemberNames.TopLevelStatementsEntryPointMethodName) && mapped is not INamedTypeSymbol)
            {
                if (mapped.ContainingType is not { } containingType)
                {
                    return null;
                }

                mapped = containingType;
            }

            var path = new List<string>();
            ISymbol? at = mapped;
            INamedTypeSymbol? outermost = null;
            while (at is not null and not INamespaceSymbol)
            {
                if (at.OriginalDefinition.GetDocumentationCommentId() is not { Length: > 0 } documentationId)
                {
                    return null;
                }

                path.Add(assembly + "|" + documentationId);
                if (at is INamedTypeSymbol type)
                {
                    outermost = type;
                }

                at = at.ContainingType ?? (ISymbol?)at.ContainingNamespace;
            }

            if (outermost?.ContainingNamespace is not { } containing)
            {
                return null;
            }

            path.Add(NamespaceId(assembly, containing));
            path.Add(assembly);
            path.Reverse();
            return new Target(path[^1], [.. path], mapped, external);
        }

        private async Task<ISymbol?> SourceSymbolAsync(string assembly, ISymbol symbol)
        {
            if (symbol.GetDocumentationCommentId() is not { Length: > 0 } id)
            {
                return null;
            }

            if (!_sources.TryGetValue((assembly, id), out var source))
            {
                source = null;
                if (_projects.TryGetValue(assembly, out var project) && await CompilationAsync(project).ConfigureAwait(false) is { } compilation)
                {
                    source = DocumentationCommentId.GetSymbolsForDeclarationId(id, compilation)
                        .FirstOrDefault(s => SymbolEqualityComparer.Default.Equals(s.ContainingAssembly, compilation.Assembly))?.OriginalDefinition;
                }

                _sources[(assembly, id)] = source;
            }

            return source;
        }

        private static string NamespaceId(string assembly, INamespaceSymbol ns) => assembly + "|N:" + NamespaceName(ns);

        private static string NamespaceName(INamespaceSymbol ns) => ns.IsGlobalNamespace ? string.Empty : ns.ToDisplayString();

        /// <summary>
        /// What a map shows for a symbol: definitions, not constructions; a property or event for its accessors; the member
        /// around a local, a parameter, a lambda or a local function. Null for what it doesn't show.
        /// </summary>
        /// <summary>
        /// The top-level statements' <c>Program</c> when <paramref name="position"/> is where it's declared: the start of
        /// the first statement, which is where Class View says it is (QA of M78a: its first call was shown instead).
        /// </summary>
        private INamedTypeSymbol? ProgramAt(SemanticModel model, int position) =>
            model.GetEnclosingSymbol(position, _cancellationToken) is IMethodSymbol { ContainingType: { } program }
            && IsTopLevelProgram(program)
            && program.Locations.Any(l => l.SourceTree == model.SyntaxTree && l.SourceSpan.Start == position)
                ? program
                : null;

        private static ISymbol? MapSymbol(ISymbol? symbol)
        {
            for (var depth = 0; symbol is not null && depth < 16; depth++)
            {
                switch (symbol)
                {
                    case IAliasSymbol alias:
                        symbol = alias.Target;
                        continue;
                    case ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ILabelSymbol or ITypeParameterSymbol or IDiscardSymbol:
                        symbol = symbol.ContainingSymbol;
                        continue;
                    case IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction }:
                        symbol = symbol.ContainingSymbol;
                        continue;
                    case IMethodSymbol { MethodKind: MethodKind.ReducedExtension, ReducedFrom: { } from }:
                        symbol = from;
                        continue;
                    case IMethodSymbol { AssociatedSymbol: { } associated } when associated is IPropertySymbol or IEventSymbol:
                        symbol = associated;
                        continue;
                    case IMethodSymbol { PartialDefinitionPart: { } definition }:
                        symbol = definition;
                        continue;
                    case IArrayTypeSymbol array:
                        symbol = array.ElementType;
                        continue;
                    case IPointerTypeSymbol pointer:
                        symbol = pointer.PointedAtType;
                        continue;
                    case INamedTypeSymbol { IsAnonymousType: true } or IErrorTypeSymbol or IDynamicTypeSymbol or IFunctionPointerTypeSymbol:
                        return null;
                    case INamedTypeSymbol { IsTupleType: true } tuple:
                        return tuple.TupleUnderlyingType?.OriginalDefinition ?? tuple.OriginalDefinition;
                    case IFieldSymbol { ContainingType.IsTupleType: true } or { ContainingType.IsAnonymousType: true }:
                        return null;
                    case INamespaceSymbol or INamedTypeSymbol or IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol:
                        return symbol.OriginalDefinition;
                    default:
                        return null;
                }
            }

            return null;
        }

        /// <summary>A node's symbol (null for an assembly) and the project to read it in, from its id.</summary>
        private async Task<(Project? Project, ISymbol? Symbol)?> ResolveAsync(string id)
        {
            var separator = id.IndexOf('|', StringComparison.Ordinal);
            var assembly = separator < 0 ? id : id[..separator];
            if (!_projects.TryGetValue(assembly, out var project))
            {
                // Outside the solution: a type or member found through any project's references.
                if (separator < 0)
                {
                    return null;
                }

                foreach (var candidate in _projects.Values)
                {
                    if (await CompilationAsync(candidate).ConfigureAwait(false) is { } compilation
                        && DocumentationCommentId.GetFirstSymbolForDeclarationId(id[(separator + 1)..], compilation) is { } external
                        && external.ContainingAssembly?.Name == assembly)
                    {
                        return (candidate, external);
                    }
                }

                return null;
            }

            if (separator < 0)
            {
                return (project, null);
            }

            if (await CompilationAsync(project).ConfigureAwait(false) is not { } owner)
            {
                return null;
            }

            var declarationId = id[(separator + 1)..];
            if (declarationId.StartsWith("N:", StringComparison.Ordinal))
            {
                return FindNamespace(owner.Assembly.GlobalNamespace, declarationId[2..]) is { } ns ? (project, ns) : null;
            }

            return DocumentationCommentId.GetSymbolsForDeclarationId(declarationId, owner)
                .FirstOrDefault(s => SymbolEqualityComparer.Default.Equals(s.ContainingAssembly, owner.Assembly)) is { } symbol
                ? (project, symbol)
                : null;
        }

        private static INamespaceSymbol? FindNamespace(INamespaceSymbol global, string name)
        {
            var ns = global;
            if (name.Length == 0)
            {
                return ns;
            }

            foreach (var part in name.Split('.'))
            {
                ns = ns.GetNamespaceMembers().FirstOrDefault(n => n.Name == part)
                     ?? ns.GetNamespaceMembers().FirstOrDefault(n => string.Equals(n.Name, part, StringComparison.OrdinalIgnoreCase));
                if (ns is null)
                {
                    return null;
                }
            }

            return ns;
        }

        private async Task<Compilation?> CompilationAsync(Project project)
        {
            if (!_compilations.TryGetValue(project.Id, out var compilation))
            {
                _compilations[project.Id] = compilation = await project.GetCompilationAsync(_cancellationToken).ConfigureAwait(false);
            }

            return compilation;
        }

        private async Task<SemanticModel?> ModelAsync(ISymbol declared, SyntaxTree tree)
        {
            if (declared.ContainingAssembly?.Name is { } assembly && _projects.TryGetValue(assembly, out var project)
                && await CompilationAsync(project).ConfigureAwait(false) is { } compilation && compilation.ContainsSyntaxTree(tree))
            {
                return compilation.GetSemanticModel(tree);
            }

            return null;
        }

        // ------------------------------------------------------------------ uses

        /// <summary>The uses of everything declared inside a symbol: a namespace's types, a type's base list and members.</summary>
        private async Task CollectAsync(ISymbol symbol, List<Use> uses)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            switch (symbol)
            {
                case INamespaceSymbol ns:
                    foreach (var type in ListedTypes(ns, symbol.ContainingAssembly))
                    {
                        await CollectAsync(type, uses).ConfigureAwait(false);
                    }

                    break;
                case INamedTypeSymbol type:
                    if (type.BaseType is { } baseType && !IsImplicitBase(baseType))
                    {
                        uses.Add(new Use(baseType, InheritsFromCategory));
                        AddTypeArguments(baseType, uses);
                    }

                    foreach (var i in type.Interfaces)
                    {
                        uses.Add(new Use(i, type.TypeKind == TypeKind.Interface ? InheritsFromCategory : ImplementsCategory));
                        AddTypeArguments(i, uses);
                    }

                    AddAttributes(type.GetAttributes(), uses);
                    foreach (var parameter in type.TypeParameters)
                    {
                        AddTypes(parameter.ConstraintTypes, uses);
                    }

                    if (type.DelegateInvokeMethod is { } invoke)
                    {
                        AddSignature(invoke, uses);
                    }

                    foreach (var child in Children(type))
                    {
                        await CollectAsync(child, uses).ConfigureAwait(false);
                    }

                    // Top-level statements: the entry point the compiler makes holds them; its uses are Program's.
                    if (IsTopLevelProgram(type))
                    {
                        foreach (var entryPoint in type.GetMembers(WellKnownMemberNames.TopLevelStatementsEntryPointMethodName))
                        {
                            await AddBodyAsync(entryPoint, uses).ConfigureAwait(false);
                        }
                    }

                    break;
                default:
                    AddSignature(symbol, uses);
                    await AddBodyAsync(symbol, uses).ConfigureAwait(false);
                    break;
            }
        }

        private static void AddSignature(ISymbol member, List<Use> uses)
        {
            AddAttributes(member.GetAttributes(), uses);
            switch (member)
            {
                case IMethodSymbol method:
                    if (!method.ReturnsVoid)
                    {
                        AddType(method.ReturnType, uses);
                    }

                    AddAttributes(method.GetReturnTypeAttributes(), uses);
                    AddParameters(method.Parameters, uses);
                    foreach (var parameter in method.TypeParameters)
                    {
                        AddTypes(parameter.ConstraintTypes, uses);
                    }

                    break;
                case IPropertySymbol property:
                    AddType(property.Type, uses);
                    AddParameters(property.Parameters, uses);
                    break;
                case IFieldSymbol field:
                    AddType(field.Type, uses);
                    break;
                case IEventSymbol e:
                    AddType(e.Type, uses);
                    break;
            }
        }

        private static void AddParameters(ImmutableArray<IParameterSymbol> parameters, List<Use> uses)
        {
            foreach (var parameter in parameters)
            {
                AddType(parameter.Type, uses);
                AddAttributes(parameter.GetAttributes(), uses);
            }
        }

        private static void AddAttributes(ImmutableArray<AttributeData> attributes, List<Use> uses)
        {
            foreach (var attribute in attributes)
            {
                if (attribute.AttributeClass is { } attributeClass)
                {
                    uses.Add(new Use(attributeClass, ReferencesCategory));
                }
            }
        }

        private static void AddTypes(IEnumerable<ITypeSymbol> types, List<Use> uses)
        {
            foreach (var type in types)
            {
                AddType(type, uses);
            }
        }

        /// <summary>A type's use, with its generic arguments' and an array's element type's.</summary>
        private static void AddType(ITypeSymbol? type, List<Use> uses)
        {
            for (var depth = 0; type is not null && depth < 8; depth++)
            {
                switch (type)
                {
                    case IArrayTypeSymbol array:
                        type = array.ElementType;
                        continue;
                    case IPointerTypeSymbol pointer:
                        type = pointer.PointedAtType;
                        continue;
                    case INamedTypeSymbol { IsTupleType: true } tuple:
                        AddTypes(tuple.TupleElements.Select(e => e.Type), uses);
                        return;
                    case INamedTypeSymbol named:
                        uses.Add(new Use(named, ReferencesCategory));
                        AddTypeArguments(named, uses);
                        return;
                    default:
                        return;
                }
            }
        }

        private static void AddTypeArguments(INamedTypeSymbol type, List<Use> uses)
        {
            if (type.IsGenericType && !SymbolEqualityComparer.Default.Equals(type, type.OriginalDefinition))
            {
                AddTypes(type.TypeArguments, uses);
            }
        }

        /// <summary>
        /// The uses in a member's code (bodies, initializers, accessors): its operations. Visual Basic declares a member on a
        /// statement inside the block that holds its body, and a field on a name inside the declarator with its initializer.
        /// </summary>
        private async Task AddBodyAsync(ISymbol member, List<Use> uses)
        {
            foreach (var reference in member.DeclaringSyntaxReferences)
            {
                var node = await reference.GetSyntaxAsync(_cancellationToken).ConfigureAwait(false);
                if (await ModelAsync(member, node.SyntaxTree).ConfigureAwait(false) is not { } model)
                {
                    continue;
                }

                if (model.GetDeclaredSymbol(node, _cancellationToken) is INamedTypeSymbol)
                {
                    continue; // a primary constructor, declared by its type: its signature is all it has
                }

                if (node.Parent is { } parent && SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(parent, _cancellationToken), member))
                {
                    node = parent;
                }
                else if (member is IFieldSymbol && node.Language == LanguageNames.VisualBasic && node.Parent is { } declarator
                         && model.GetDeclaredSymbol(declarator, _cancellationToken) is not INamedTypeSymbol)
                {
                    node = declarator;
                }

                foreach (var root in RootOperations(model, node))
                {
                    foreach (var operation in root.DescendantsAndSelf())
                    {
                        AddOperation(operation, uses);
                    }
                }
            }
        }

        /// <summary>The operation trees in a node (a body, an initializer, an attribute's arguments), each once.</summary>
        private List<IOperation> RootOperations(SemanticModel model, SyntaxNode node)
        {
            var roots = new List<IOperation>();
            foreach (var descendant in node.DescendantNodesAndSelf())
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (model.GetOperation(descendant, _cancellationToken) is { } operation)
                {
                    var root = operation;
                    while (root.Parent is not null)
                    {
                        root = root.Parent;
                    }

                    if (!roots.Contains(root))
                    {
                        roots.Add(root);
                    }
                }
            }

            return roots;
        }

        private static void AddOperation(IOperation operation, List<Use> uses)
        {
            switch (operation)
            {
                case IInvocationOperation invocation:
                    var target = invocation.TargetMethod;
                    if (target.MethodKind is MethodKind.LocalFunction or MethodKind.AnonymousFunction or MethodKind.DelegateInvoke
                        || (target.MethodKind == MethodKind.Constructor && target.ContainingType.SpecialType == SpecialType.System_Object))
                    {
                        break;
                    }

                    uses.Add(new Use(target, target.AssociatedSymbol is IPropertySymbol or IEventSymbol ? ReferencesCategory : CallsCategory));
                    if (target.IsGenericMethod)
                    {
                        AddTypes(target.TypeArguments, uses);
                    }

                    break;
                case IObjectCreationOperation creation:
                    if (creation.Constructor is { } constructor)
                    {
                        uses.Add(new Use(constructor, CallsCategory));
                    }
                    else if (creation.Type is { } created)
                    {
                        AddType(created, uses);
                    }

                    break;
                case IPropertyReferenceOperation property:
                    uses.Add(new Use(property.Property, ReferencesCategory));
                    break;
                case IFieldReferenceOperation field when !field.IsDeclaration:
                    uses.Add(new Use(field.Field, ReferencesCategory));
                    break;
                case IEventReferenceOperation e:
                    uses.Add(new Use(e.Event, ReferencesCategory));
                    break;
                case IMethodReferenceOperation method when method.Method.MethodKind is not (MethodKind.LocalFunction or MethodKind.AnonymousFunction):
                    uses.Add(new Use(method.Method, ReferencesCategory));
                    break;
                case ITypeOfOperation typeOf:
                    AddType(typeOf.TypeOperand, uses);
                    break;
                case ISizeOfOperation sizeOf:
                    AddType(sizeOf.TypeOperand, uses);
                    break;
                case IIsTypeOperation isType:
                    AddType(isType.TypeOperand, uses);
                    break;
                case IDeclarationPatternOperation declaration:
                    AddType(declaration.MatchedType, uses);
                    break;
                case ITypePatternOperation typePattern:
                    AddType(typePattern.MatchedType, uses);
                    break;
                case IConversionOperation conversion:
                    if (conversion.OperatorMethod is { } conversionOperator)
                    {
                        uses.Add(new Use(conversionOperator, CallsCategory));
                    }

                    if (!conversion.IsImplicit)
                    {
                        AddType(conversion.Type, uses);
                    }

                    break;
                case IBinaryOperation { OperatorMethod: { } binaryOperator }:
                    uses.Add(new Use(binaryOperator, CallsCategory));
                    break;
                case IUnaryOperation { OperatorMethod: { } unaryOperator }:
                    uses.Add(new Use(unaryOperator, CallsCategory));
                    break;
                case IVariableDeclaratorOperation declarator:
                    AddType(declarator.Symbol.Type, uses);
                    break;
                case IArrayCreationOperation array:
                    AddType(array.Type, uses);
                    break;
                case IDefaultValueOperation { IsImplicit: false } defaultValue:
                    AddType(defaultValue.Type, uses);
                    break;
                case ICatchClauseOperation catchClause:
                    AddType(catchClause.ExceptionType, uses);
                    break;
            }
        }

        // ------------------------------------------------------------------ what a map lists

        private static IEnumerable<INamespaceSymbol> Namespaces(INamespaceSymbol ns)
        {
            yield return ns;
            foreach (var child in ns.GetNamespaceMembers())
            {
                foreach (var descendant in Namespaces(child))
                {
                    yield return descendant;
                }
            }
        }

        /// <summary>A namespace's types declared in source in an assembly (not those of other assemblies it merges).</summary>
        private static IEnumerable<INamedTypeSymbol> ListedTypes(INamespaceSymbol ns, IAssemblySymbol assembly) =>
            ns.GetTypeMembers().Where(t => SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, assembly) && IsListedType(t));

        private static bool IsListedType(INamedTypeSymbol type) =>
            ((!type.IsImplicitlyDeclared && type.CanBeReferencedByName) || IsTopLevelProgram(type)) && type.Locations.Any(l => l.SourceTree is { } tree && !IsGeneratedFile(tree));

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SyntaxTree, object> s_generated = [];

        /// <summary>
        /// A file a tool wrote, marked as such at its top (<c>// &lt;auto-generated&gt;</c>): the test platform's entry
        /// point, resource designers, source generators' output. A type declared only there isn't the app's own design, so
        /// it's left off the map (QA of M78a: every test project showed <c>__MicrosoftTestPlatformAutoGeneratedProgram</c>).
        /// </summary>
        private static bool IsGeneratedFile(SyntaxTree tree) =>
            (bool)s_generated.GetValue(tree, static t =>
            {
                var text = t.GetText();
                var head = text.ToString(new TextSpan(0, Math.Min(text.Length, 2048)));
                var code = head.TrimStart();
                return (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith('\'') || code.StartsWith("/*", StringComparison.Ordinal))
                    && head.Contains("<auto-generated", StringComparison.OrdinalIgnoreCase);
            });

        /// <summary>
        /// The <c>Program</c> class of top-level statements (the compiler's, or a partial one the app declares too): on the map
        /// as the class that holds them, so an app written that way (every new console app) shows what its statements use.
        /// Only the compiler names a method <c>&lt;Main&gt;$</c>.
        /// </summary>
        private static bool IsTopLevelProgram(INamedTypeSymbol type) =>
            type.Name == WellKnownMemberNames.TopLevelStatementsEntryPointTypeName
            && type.GetMembers(WellKnownMemberNames.TopLevelStatementsEntryPointMethodName).Length > 0;

        /// <summary>A type's nested types and members declared in source, without accessors and what the compiler makes.</summary>
        private static IEnumerable<ISymbol> Children(INamedTypeSymbol type) =>
            type.GetMembers().Where(m => m switch
            {
                INamedTypeSymbol nested => IsListedType(nested),
                IMethodSymbol { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise } => false,
                IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor or MethodKind.UserDefinedOperator or MethodKind.Conversion } method =>
                    !method.IsImplicitlyDeclared && method.Locations.Any(l => l.IsInSource),
                IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol => !m.IsImplicitlyDeclared && m.CanBeReferencedByName && m.Locations.Any(l => l.IsInSource),
                _ => false,
            });

        private static IEnumerable<T> Sorted<T>(IEnumerable<T> symbols)
            where T : ISymbol =>
            symbols.OrderBy(s => CategoryOrder(Category(s))).ThenBy(s => s.ToDisplayString(s_label), StringComparer.OrdinalIgnoreCase).ThenBy(s => s.GetDocumentationCommentId(), StringComparer.Ordinal);

        /// <summary>Whether a base type is the one a type has without saying (object, ValueType, Enum, the delegates').</summary>
        private static bool IsImplicitBase(INamedTypeSymbol baseType) =>
            baseType.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType or SpecialType.System_Enum or SpecialType.System_MulticastDelegate or SpecialType.System_Delegate;

        private static string Category(ISymbol symbol) => symbol switch
        {
            INamespaceSymbol => NamespaceCategory,
            INamedTypeSymbol { IsRecord: true } => "Record",
            INamedTypeSymbol type => type.TypeKind switch
            {
                TypeKind.Interface => "Interface",
                TypeKind.Struct => "Struct",
                TypeKind.Enum => "Enum",
                TypeKind.Delegate => "Delegate",
                TypeKind.Module => "Module",
                _ => "Class",
            },
            IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } => "Constructor",
            IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion } => "Operator",
            IMethodSymbol => "Method",
            IPropertySymbol => "Property",
            IFieldSymbol => "Field",
            IEventSymbol => "Event",
            _ => string.Empty,
        };

        private static int CategoryOrder(string category) => category switch
        {
            "Class" or "Record" or "Interface" or "Struct" or "Enum" or "Delegate" or "Module" => 0,
            "Field" => 1,
            "Constructor" => 2,
            "Property" => 3,
            "Event" => 4,
            "Method" => 5,
            "Operator" => 6,
            _ => 7,
        };

        private static string? Accessibility(Microsoft.CodeAnalysis.Accessibility accessibility) => accessibility switch
        {
            Microsoft.CodeAnalysis.Accessibility.Public => "Public",
            Microsoft.CodeAnalysis.Accessibility.Internal => "Internal",
            Microsoft.CodeAnalysis.Accessibility.Protected => "Protected",
            Microsoft.CodeAnalysis.Accessibility.Private => "Private",
            Microsoft.CodeAnalysis.Accessibility.ProtectedOrInternal => "ProtectedInternal",
            Microsoft.CodeAnalysis.Accessibility.ProtectedAndInternal => "PrivateProtected",
            _ => null,
        };
    }
}
