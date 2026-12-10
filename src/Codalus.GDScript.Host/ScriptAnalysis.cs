using Codalus.GDScript.Api;
using Codalus.GDScript.Host.Project;
using Codalus.GDScript.Host.Semantics;

namespace Codalus.GDScript.Host;

/// <summary>
/// One version of a script, analysed: the single place where the host runs Godot's front end on a file. Every feature
/// reads a script through it, for its tree, its errors and warnings, and the types of its expressions.
/// </summary>
/// <remarks>
/// Today it runs Godot's parser (ported), applies <c>@warning_ignore</c> as Godot's analyzer does and raises the parser's
/// warnings, and answers the types the tree states (<see cref="TypeOf"/>, by <see cref="TreeTypes"/>).
/// TODO(issue): when the port of Godot's analyzer (<c>GDScriptAnalyzer</c>) lands in <c>src/Codalus.GDScript</c>, run it
/// here after the parse (with an <see cref="IGodotEnvironment"/> over the project, <see cref="ProjectEnvironment"/>):
/// its errors and warnings join <see cref="Errors"/> and <see cref="Warnings"/> through the parser as Godot's do, and
/// <see cref="TypeOf"/> reads the analyzer's <see cref="Node.Datatype"/> before falling back to <see cref="TreeTypes"/>.
/// Nothing else changes: completion, hover, signature help, navigation and rename ask this class.
/// </remarks>
internal sealed class ScriptAnalysis
{
    private Dictionary<SuiteNode, (ClassNode Class, FunctionNode? Function)>? _scopes;
    private Dictionary<Node, Node>? _parents;
    private readonly Lock _gate = new();

    private ScriptAnalysis(GodotProject project, string path, SourceText text, int? version, GDScriptParser parser)
    {
        Project = project;
        Path = path;
        Text = text;
        Version = version;
        Parser = parser;
        Tree = parser.GetTree();
    }

    public GodotProject Project { get; }

    /// <summary>The file's full path.</summary>
    public string Path { get; }

    /// <summary>The file's <c>res://</c> path in its project.</summary>
    public string ResPath => Project.ToResPath(Path);

    public SourceText Text { get; }

    /// <summary>The open document's version this is of, or null for the file on disk.</summary>
    public int? Version { get; }

    public GDScriptParser Parser { get; }

    /// <summary>The script's class: its members, inner classes and their bodies.</summary>
    public ClassNode? Tree { get; }

    public IReadOnlyList<ParserError> Errors => Parser.GetErrors();

    public IReadOnlyList<GDScriptWarning> Warnings => Parser.GetWarnings();

    /// <summary>The script's global class name (<c>class_name</c>), or null.</summary>
    public string? ClassName => Tree?.Identifier?.Name is { Length: > 0 } name ? name : null;

    /// <summary>What the cursor is on, for an analysis made by <see cref="ForCompletion"/>.</summary>
    public CompletionContext CompletionContext => Parser.GetCompletionContext();

    public static ScriptAnalysis Analyze(GodotProject project, string path, SourceText text, int? version)
    {
        var parser = new GDScriptParser
        {
            WarningSettings = project.Settings.Warnings,
            Environment = new ProjectEnvironment(project),
        };
        parser.Parse(text.Text, project.ToResPath(path), forCompletion: false);
        WarningIgnores.Apply(parser);
        // TODO(issue): Godot's analyzer here (see the remarks above).
        return new ScriptAnalysis(project, path, text, version, parser);
    }

    /// <summary>
    /// The script parsed for completion at <paramref name="offset"/>, as Godot's editor does (the cursor marked in the
    /// source): <see cref="CompletionContext"/> says what is being completed. Its offsets are the text's.
    /// </summary>
    public static ScriptAnalysis ForCompletion(GodotProject project, string path, SourceText text, int offset)
    {
        var parser = new GDScriptParser { Environment = new ProjectEnvironment(project) };
        parser.Parse(text.Text.Insert(Math.Clamp(offset, 0, text.Length), "\uFFFF"), project.ToResPath(path), forCompletion: true);
        // TODO(issue): Godot's analyzer here too, as its completion does (see the remarks above).
        return new ScriptAnalysis(project, path, text, null, parser);
    }

    /// <summary>
    /// The type of <paramref name="expression"/>, as far as it is known: today the cases the tree answers (a typed
    /// variable, <c>self</c>, a class's name, a literal, a node path, a call of a typed function…). The analyzer hook.
    /// </summary>
    public GDType? TypeOf(ExpressionNode expression) => new TreeTypes(this).TypeOf(expression);

    /// <summary>The class and function a block is in.</summary>
    public (ClassNode Class, FunctionNode? Function)? ScopeOf(SuiteNode suite)
    {
        lock (_gate)
        {
            _scopes ??= BuildScopes();
        }

        return _scopes.TryGetValue(suite, out var scope) ? scope : null;
    }

    /// <summary>The node <paramref name="node"/> is a child of in the tree, or null for the root.</summary>
    public Node? ParentOf(Node node)
    {
        lock (_gate)
        {
            if (_parents is null)
            {
                _parents = new Dictionary<Node, Node>(ReferenceEqualityComparer.Instance);
                if (Tree is not null)
                {
                    foreach (var (child, parent) in Syntax.Descendants(Tree))
                    {
                        if (parent is not null)
                        {
                            _parents.TryAdd(child, parent);
                        }
                    }
                }
            }
        }

        return _parents.GetValueOrDefault(node);
    }

    /// <summary>The innermost class that contains <paramref name="offset"/>.</summary>
    public ClassNode? ClassAt(int offset) =>
        Tree is null ? null : Syntax.PathTo(Tree, offset).OfType<ClassNode>().LastOrDefault() ?? Tree;

    private Dictionary<SuiteNode, (ClassNode, FunctionNode?)> BuildScopes()
    {
        var scopes = new Dictionary<SuiteNode, (ClassNode, FunctionNode?)>(ReferenceEqualityComparer.Instance);
        if (Tree is null)
        {
            return scopes;
        }

        void Visit(Node node, ClassNode @class, FunctionNode? function)
        {
            switch (node)
            {
                case ClassNode inner when !ReferenceEquals(inner, @class):
                    @class = inner;
                    function = null;
                    break;
                case FunctionNode f:
                    function = f;
                    break;
                case SuiteNode suite:
                    scopes.TryAdd(suite, (@class, function));
                    break;
            }

            foreach (var child in Syntax.Children(node))
            {
                Visit(child, @class, function);
            }
        }

        Visit(Tree, Tree, null);
        return scopes;
    }

    /// <summary>The engine's classes and the project's global classes, for the parser's annotations (and the analyzer's).</summary>
    private sealed class ProjectEnvironment(GodotProject project) : IGodotEnvironment
    {
        private static GodotApi Api => GodotApi.Load();

        public bool ClassExists(string className) => Api.Find(className) is { Kind: ClassKind.Object };

        public bool IsClassExposed(string className) => ClassExists(className);

        public bool IsParentClass(string className, string parentClass) => className == parentClass || Api.IsSubclassOf(className, parentClass);

        public bool IsGlobalClass(string name) => project.ClassNameScript(name) is not null;

        public string GetGlobalClassNativeBase(string name) => project.NativeBaseOf(name) ?? string.Empty;

        public IScriptType? LoadScript(string path) => null;
    }
}

/// <summary>
/// Applies a parsed script's <c>@warning_ignore</c> annotations as Godot's analyzer does (it resolves each member's and
/// statement's annotations, then applies them), then the parser's pending warnings: the parser leaves both to the
/// analyzer. TODO(issue): the analyzer's port does this; remove it then.
/// </summary>
internal static class WarningIgnores
{
    public static void Apply(GDScriptParser parser)
    {
        if (parser.GetTree() is { } head)
        {
            foreach (var (node, parent) in Syntax.Descendants(head))
            {
                foreach (var annotation in node.Annotations)
                {
                    if (annotation.Name != "@warning_ignore" || annotation.IsApplied || !GDScriptParser.AnnotationExists(annotation.Name))
                    {
                        continue;
                    }

                    // The analyzer reduces each argument to a constant; a warning's name is a string literal.
                    annotation.ResolvedArguments.Clear();
                    foreach (var argument in annotation.Arguments)
                    {
                        if (argument is LiteralNode literal)
                        {
                            annotation.ResolvedArguments.Add(literal.Value);
                        }
                    }

                    annotation.Apply(parser, node, parent as ClassNode);
                }
            }
        }

        parser.ApplyPendingWarnings();
    }
}
