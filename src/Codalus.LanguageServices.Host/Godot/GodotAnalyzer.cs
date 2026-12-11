using System.Collections.Concurrent;
using System.Collections.Immutable;
using Codalus.Godot;
using Codalus.Workbench.Localization.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

// The rules for analyzers that compilers load: this one runs in the language host only (with Workspaces, on the host's
// .NET, its IDs documented in the user guide), never in a build.
#pragma warning disable RS1036, RS1038, RS1041, RS2008

namespace Codalus.LanguageServices.Host.Godot;

/// <summary>
/// C# checked against the Godot game it belongs to (ADR 0121): <c>res://</c> paths that name no file (GODOT0001),
/// <c>GetNode</c> paths that name no node of the scenes the script is attached to (GODOT0002) or a node of another type
/// than the one asked for (GODOT0003), and input actions <c>project.godot</c> doesn't declare (GODOT0004). An IDE
/// analyzer (<see cref="Features.ProviderCatalog.IdeAnalyzers"/>), so its warnings come with the open document's
/// diagnostics, in the lightbulb with their fixes, and follow <c>#pragma</c>, <c>.editorconfig</c> and
/// <c>[SuppressMessage]</c> as any analyzer's. It runs only in projects that reference GodotSharp (it has
/// <c>Godot.Node</c>), finds the game from the Godot .NET SDK's <c>GodotProjectDir</c> or the <c>project.godot</c> above
/// the file, and says nothing where the game decides at run time (a path above the scene's root, into an instance it can't
/// read, a script attached to no scene).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class GodotAnalyzer(GodotGames games) : DiagnosticAnalyzer
{
    public const string MissingFileId = "GODOT0001";
    public const string MissingNodeId = "GODOT0002";
    public const string NodeTypeId = "GODOT0003";
    public const string MissingActionId = "GODOT0004";

    /// <summary>The paths a GODOT0001 fix may change to, separated by new lines (the code fix reads them).</summary>
    public const string CandidatesProperty = "candidates";

    private const string Category = "Godot";

    public GodotAnalyzer()
        : this(GodotGames.Shared)
    {
    }

    internal static readonly DiagnosticDescriptor MissingFile = new(MissingFileId,
        new HostString(() => Localizer.Get("godot.diagnostic.missingFile.title", "A res:// path names no file of the game")),
        new HostString(() => Localizer.Get("godot.diagnostic.missingFile", "'{0}' names no file of the Godot game.")),
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor FileInOtherCase = new(MissingFileId,
        new HostString(() => Localizer.Get("godot.diagnostic.missingFile.title", "A res:// path names no file of the game")),
        new HostString(() => Localizer.Get("godot.diagnostic.fileInOtherCase", "'{0}' names '{1}' in another case: Windows and macOS find it, an exported game doesn't.")),
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor MissingNode = new(MissingNodeId,
        new HostString(() => Localizer.Get("godot.diagnostic.missingNode.title", "A node path names no node of the scene")),
        new HostString(() => Localizer.Get("godot.diagnostic.missingNode", "'{0}' names no node in {1}.")),
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor MissingRootNode = new(MissingNodeId,
        new HostString(() => Localizer.Get("godot.diagnostic.missingNode.title", "A node path names no node of the scene")),
        new HostString(() => Localizer.Get("godot.diagnostic.missingRootNode", "'{0}' names no node: '{1}' is neither an autoload nor the root of a scene.")),
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor NodeType = new(NodeTypeId,
        new HostString(() => Localizer.Get("godot.diagnostic.nodeType.title", "A node isn't of the type asked for")),
        new HostString(() => Localizer.Get("godot.diagnostic.nodeType", "The node at '{0}' is a {1} in {2}, not a {3}.")),
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor MissingAction = new(MissingActionId,
        new HostString(() => Localizer.Get("godot.diagnostic.missingAction.title", "An input action isn't declared")),
        new HostString(() => Localizer.Get("godot.diagnostic.missingAction", "The input action '{0}' isn't declared in project.godot.")),
        Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [MissingFile, FileInOtherCase, MissingNode, MissingRootNode, NodeType, MissingAction];

    /// <summary>The language service's: declared after the descriptors, which static initialization sets in order before it.</summary>
    public static GodotAnalyzer Instance { get; } = new();

    /// <summary>Node's methods that take a path from the node they're called on.</summary>
    private static readonly ImmutableHashSet<string> s_nodePathMethods = ["GetNode", "GetNodeOrNull", "HasNode"];

    /// <summary>The classes whose methods take input actions (any <c>StringName</c> parameter): all but <c>InputMap.AddAction</c>, which makes one.</summary>
    private static readonly ImmutableHashSet<string> s_inputClasses = ["Godot.Input", "Godot.InputMap", "Godot.InputEvent"];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (start.Compilation.GetTypeByMetadataName("Godot.Node") is not { } node)
            {
                return;
            }

            start.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.GodotProjectDir", out var configured);
            var symbols = new Symbols(start.Compilation, node);
            start.RegisterSemanticModelAction(model =>
            {
                if (games.RootOf(configured, model.SemanticModel.SyntaxTree.FilePath) is { } root && games.Project(root) is { } project)
                {
                    new Check(project, symbols, model).Run();
                }
            });
        });
    }

    /// <summary>What one compilation's checks look up once: Godot's types and the C# class of each script.</summary>
    private sealed class Symbols(Compilation compilation, INamedTypeSymbol node)
    {
        private readonly ConcurrentDictionary<string, INamedTypeSymbol?> _scripts = new(Paths.Comparer);
        private Dictionary<string, SyntaxTree>? _trees;

        public Compilation Compilation { get; } = compilation;

        public INamedTypeSymbol Node { get; } = node;

        public INamedTypeSymbol? StringName { get; } = compilation.GetTypeByMetadataName("Godot.StringName");

        public INamedTypeSymbol? NodePath { get; } = compilation.GetTypeByMetadataName("Godot.NodePath");

        public INamedTypeSymbol? Export { get; } = compilation.GetTypeByMetadataName("Godot.ExportAttribute");

        public INamedTypeSymbol? SceneTree { get; } = compilation.GetTypeByMetadataName("Godot.SceneTree");

        public INamedTypeSymbol? InputMap { get; } = compilation.GetTypeByMetadataName("Godot.InputMap");

        /// <summary>The C# type of an engine class (<c>Object</c> is <c>GodotObject</c> in C#).</summary>
        public INamedTypeSymbol? EngineType(string name) => Compilation.GetTypeByMetadataName("Godot." + (name == "Object" ? "GodotObject" : name));

        /// <summary>The class a C# script file declares, named as the file (Godot's rule); null for another language or a file not in the project.</summary>
        public INamedTypeSymbol? ScriptClass(GodotProject project, string scriptPath) =>
            !scriptPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? null : _scripts.GetOrAdd(scriptPath, path =>
            {
                if (project.ToDiskPath(path) is not { } disk)
                {
                    return null;
                }

                var trees = Volatile.Read(ref _trees);
                if (trees is null)
                {
                    trees = new Dictionary<string, SyntaxTree>(Paths.Comparer);
                    foreach (var tree in Compilation.SyntaxTrees.Where(t => t.FilePath.Length > 0))
                    {
                        trees.TryAdd(Path.GetFullPath(tree.FilePath), tree);
                    }

                    Volatile.Write(ref _trees, trees);
                }

                if (!trees.TryGetValue(disk, out var file))
                {
                    return null;
                }

                var name = Path.GetFileNameWithoutExtension(disk);
                return Compilation.GetSymbolsWithName(name, SymbolFilter.Type).OfType<INamedTypeSymbol>()
                    .FirstOrDefault(t => t.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == file));
            });
    }

    /// <summary>One document's checks.</summary>
    private sealed class Check(GodotProject project, Symbols symbols, SemanticModelAnalysisContext context)
    {
        private SemanticModel Model => context.SemanticModel;

        private CancellationToken Token => context.CancellationToken;

        public void Run()
        {
            var root = Model.SyntaxTree.GetRoot(Token);
            var actions = new List<(string Name, Location Where)>();
            var added = new HashSet<string>(StringComparer.Ordinal);
            foreach (var syntax in root.DescendantNodes())
            {
                Token.ThrowIfCancellationRequested();
                switch (syntax)
                {
                    case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                        CheckResPath(literal);
                        break;
                    case InvocationExpressionSyntax invocation when Model.GetOperation(invocation, Token) is IInvocationOperation operation:
                        CheckInvocation(operation, actions, added);
                        break;
                    case PropertyDeclarationSyntax { Initializer.Value: { } value } property when Model.GetDeclaredSymbol(property, Token) is { } symbol:
                        CheckExportDefault(symbol, symbol.Type, value);
                        break;
                    case VariableDeclaratorSyntax { Initializer.Value: { } value } variable when Model.GetDeclaredSymbol(variable, Token) is IFieldSymbol field:
                        CheckExportDefault(field, field.Type, value);
                        break;
                }
            }

            // An action the file makes itself (InputMap.AddAction("dash")) exists when it's asked for.
            foreach (var (name, where) in actions.Where(a => !added.Contains(a.Name)))
            {
                context.ReportDiagnostic(Diagnostic.Create(MissingAction, where, name));
            }
        }

        // ------------------------------------------------------------------ GODOT0001: res:// paths

        private void CheckResPath(LiteralExpressionSyntax literal)
        {
            var path = literal.Token.ValueText;
            if (!GodotPaths.IsResPath(path) || IsPartOfAPath(literal) || path.AsSpan().IndexOfAny("{}*%") >= 0 || project.Exists(path))
            {
                return;
            }

            var file = GodotPaths.WithoutSubresource(path);
            var subresource = path[file.Length..];
            if (project.InOtherCase(file) is { } other)
            {
                context.ReportDiagnostic(Diagnostic.Create(FileInOtherCase, literal.GetLocation(),
                    ImmutableDictionary<string, string?>.Empty.Add(CandidatesProperty, other + subresource), path, other));
                return;
            }

            var name = GodotPaths.FileName(GodotPaths.Simplify(file));
            var candidates = name.Length == 0 ? [] : project.FilesNamed(name).Take(5).Select(c => c + subresource).ToList();
            context.ReportDiagnostic(Diagnostic.Create(MissingFile, literal.GetLocation(),
                candidates.Count == 0 ? null : ImmutableDictionary<string, string?>.Empty.Add(CandidatesProperty, string.Join('\n', candidates)), path));
        }

        /// <summary>A literal that is part of a path made at run time (<c>"res://levels/" + name</c>, <c>$"…"</c>).</summary>
        private static bool IsPartOfAPath(LiteralExpressionSyntax literal)
        {
            var parent = literal.Parent;
            while (parent is ParenthesizedExpressionSyntax)
            {
                parent = parent.Parent;
            }

            return parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } or InterpolationSyntax
                || (parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax { Expression: var callee } }
                    && callee.ToString() is var called && (called.EndsWith("PathJoin", StringComparison.Ordinal) || called.EndsWith("Combine", StringComparison.Ordinal)
                        || called.EndsWith("Format", StringComparison.Ordinal) || called.EndsWith("Concat", StringComparison.Ordinal)));
        }

        // ------------------------------------------------------------------ GODOT0002 and GODOT0003: node paths

        private void CheckInvocation(IInvocationOperation invocation, List<(string, Location)> actions, HashSet<string> added)
        {
            var method = invocation.TargetMethod;
            if (s_nodePathMethods.Contains(method.Name) && SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, symbols.Node)
                && invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0) is { } argument && ConstantString(argument.Value) is { } path)
            {
                var asked = method.Name != "HasNode" && method.IsGenericMethod && method.TypeArguments[0] is INamedTypeSymbol type ? type : null;
                switch (invocation.Instance)
                {
                    case IInstanceReferenceOperation { Type: INamedTypeSymbol self }:
                        CheckNodePath(path.Text, path.Where, self, rootRelative: false, asked, attachedTo: null);
                        break;
                    case IPropertyReferenceOperation { Property.Name: "Root" } property
                        when SymbolEqualityComparer.Default.Equals(property.Property.ContainingType, symbols.SceneTree):
                        CheckNodePath(path.Text, path.Where, null, rootRelative: true, asked, attachedTo: null);
                        break;
                    default:
                        CheckNodePath(path.Text, path.Where, null, rootRelative: false, asked, attachedTo: null);
                        break;
                }

                return;
            }

            var container = method.ContainingType;
            for (var type = container; type is not null; type = type.BaseType)
            {
                if (!s_inputClasses.Contains(type.ToDisplayString()))
                {
                    continue;
                }

                var adds = method.Name == "AddAction" && SymbolEqualityComparer.Default.Equals(container, symbols.InputMap);
                foreach (var given in invocation.Arguments)
                {
                    if (given.Parameter is { } parameter && SymbolEqualityComparer.Default.Equals(parameter.Type, symbols.StringName)
                        && ConstantString(given.Value) is { } action)
                    {
                        if (adds)
                        {
                            added.Add(action.Text);
                        }
                        else if (!project.HasInputAction(action.Text))
                        {
                            actions.Add((action.Text, action.Where));
                        }
                    }
                }

                break;
            }
        }

        /// <summary><c>[Export] NodePath Target = "../Target";</c>: the path's default, where the scene doesn't set the property.</summary>
        private void CheckExportDefault(ISymbol member, ITypeSymbol type, ExpressionSyntax value)
        {
            if (!SymbolEqualityComparer.Default.Equals(type, symbols.NodePath) || symbols.Export is null
                || !member.GetAttributes().Any(a => a.AttributeClass is { } attribute && attribute.InheritsFromOrEquals(symbols.Export))
                || Model.GetOperation(value, Token) is not { } operation || ConstantString(operation) is not { } path)
            {
                return;
            }

            CheckNodePath(path.Text, path.Where, member.ContainingType, rootRelative: false, asked: null, attachedTo: member.Name);
        }

        /// <param name="origin">The class whose node the path starts at (a call on <c>this</c>); null for a call on another node, where only absolute paths are known.</param>
        /// <param name="rootRelative">A call on <c>GetTree().Root</c>: the path starts at <c>/root</c>.</param>
        /// <param name="asked">The type <c>GetNode&lt;T&gt;</c> asks for.</param>
        /// <param name="attachedTo">An exported property's name: scenes that set it don't use the default.</param>
        private void CheckNodePath(string text, Location where, INamedTypeSymbol? origin, bool rootRelative, INamedTypeSymbol? asked, string? attachedTo)
        {
            var path = GodotNodePath.Parse(text);
            if (path.IsEmpty)
            {
                return;
            }

            if (rootRelative && !path.IsAbsolute)
            {
                path = path with { IsAbsolute = true, Names = path.Names.Insert(0, "root") };
            }

            List<(string Scene, GodotNodeLookup Lookup)> results;
            if (path.IsAbsolute)
            {
                if (Absolute(path) is not { } absolute)
                {
                    return;
                }

                if (absolute.Count == 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(MissingRootNode, where, text, path.Names[1]));
                    return;
                }

                results = absolute;
            }
            else if (origin is not null)
            {
                results = [.. Contexts(origin).Where(c => attachedTo is null || !c.Node.Properties.ContainsKey(attachedTo)).Select(c => (c.ScenePath, c.Node.Resolve(path)))];
            }
            else
            {
                return;
            }

            if (results.Count == 0 || results.Any(r => r.Lookup.Result == GodotNodeLookupResult.Unknown))
            {
                return;
            }

            if (results.All(r => r.Lookup.Result == GodotNodeLookupResult.NotFound))
            {
                context.ReportDiagnostic(Diagnostic.Create(MissingNode, where, text, Scenes(results.Select(r => r.Scene))));
                return;
            }

            if (asked is null || asked.TypeKind == TypeKind.TypeParameter)
            {
                return;
            }

            // The node's type in each scene that has it: report only when none is the type asked for.
            var wrong = new List<(string Scene, ITypeSymbol Type)>();
            foreach (var (scene, lookup) in results.Where(r => r.Lookup.Result == GodotNodeLookupResult.Found))
            {
                if (TypeOf(lookup.Node!) is not { } type || symbols.Compilation.HasImplicitConversion(type, asked))
                {
                    return;
                }

                wrong.Add((scene, type));
            }

            if (wrong.Count > 0)
            {
                var type = wrong[0].Type;
                context.ReportDiagnostic(Diagnostic.Create(NodeType, where, text, type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), Scenes(wrong.Select(w => w.Scene)),
                    asked.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            }
        }

        private static string Scenes(IEnumerable<string> scenes) => string.Join(", ", scenes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

        /// <summary>The nodes a class's script is on, in every scene's tree: its own file's, and those of classes that derive from it.</summary>
        private IEnumerable<GodotScriptAttachment> Contexts(INamedTypeSymbol origin)
        {
            var definition = origin.OriginalDefinition;
            foreach (var script in project.AttachedScripts)
            {
                if (symbols.ScriptClass(project, script) is { } attached && attached.InheritsFromOrEquals(definition))
                {
                    foreach (var attachment in project.Attachments(script))
                    {
                        yield return attachment;
                    }
                }
            }
        }

        /// <summary>
        /// An absolute path's lookups: <c>/root/Name/…</c> in the autoload <c>Name</c>, or in the scenes whose root is named
        /// so (the main scene and those changed to). Empty when <c>Name</c> is neither; null when nothing can be said.
        /// </summary>
        private List<(string Scene, GodotNodeLookup Lookup)>? Absolute(GodotNodePath path)
        {
            if (path.Names.Length < 2 || path.Names[0] != "root")
            {
                return null;
            }

            var name = path.Names[1];
            var rest = path with { IsAbsolute = false, Names = path.Names.RemoveRange(0, 2) };
            if (project.Autoloads.FirstOrDefault(a => a.Autoload.Name == name) is { Autoload: not null } autoload)
            {
                if (autoload.Path is { } loaded && loaded.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) && project.SceneTree(loaded).Root is { } scene)
                {
                    return [(loaded, scene.Resolve(rest))];
                }

                return null; // a script, or a scene that can't be read: its node's children are made at run time
            }

            var roots = project.Scenes.Select(s => (Scene: s, Root: project.SceneTree(s).Root)).Where(s => s.Root?.Name == name).ToList();
            return [.. roots.Select(r => (r.Scene, r.Root!.Resolve(rest)))];
        }

        /// <summary>A node's C# type: its C# script's class, else its engine class's (a GDScript script's object is its engine class in C#).</summary>
        private ITypeSymbol? TypeOf(GodotSceneNode node) =>
            node.Script is { } script && script.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                ? symbols.ScriptClass(project, script)
                : node.Type is { } type ? symbols.EngineType(type) : null;

        /// <summary>A constant string and where it's written: a literal or constant, through <c>NodePath</c>/<c>StringName</c>'s conversions and constructors.</summary>
        private static (string Text, Location Where)? ConstantString(IOperation operation)
        {
            while (true)
            {
                switch (operation)
                {
                    case IConversionOperation conversion:
                        operation = conversion.Operand;
                        continue;
                    case IObjectCreationOperation { Arguments.Length: 1 } creation:
                        operation = creation.Arguments[0].Value;
                        continue;
                    case { ConstantValue: { HasValue: true, Value: string text } }:
                        return (text, operation.Syntax.GetLocation());
                    default:
                        return null;
                }
            }
        }
    }
}

/// <summary>A message of the host's own, in the language the shell names (<see cref="HostLocalization"/>) when Roslyn formats it.</summary>
internal sealed class HostString(Func<string> text) : LocalizableString
{
    protected override string GetText(IFormatProvider? formatProvider) => text();

    protected override bool AreEqual(object? other) => other is HostString o && o.GetText(null) == GetText(null);

    protected override int GetHash() => StringComparer.Ordinal.GetHashCode(GetText(null));
}

internal static class GodotSymbolExtensions
{
    /// <summary>Whether a class is <paramref name="ancestor"/> or derives from it.</summary>
    public static bool InheritsFromOrEquals(this INamedTypeSymbol type, INamedTypeSymbol ancestor)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, ancestor.OriginalDefinition))
            {
                return true;
            }
        }

        return false;
    }
}
