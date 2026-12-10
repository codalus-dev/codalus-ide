using Codalus.GDScript.Api;
using Codalus.GDScript.Host.Project;
using Codalus.GDScript.Host.Semantics;

namespace Codalus.GDScript.Host;

/// <summary>
/// One version of a script, analysed: the single place where the host runs Godot's front end on a file. Every feature
/// reads a script through it, for its tree, its errors and warnings, and the types of its expressions.
/// </summary>
/// <remarks>
/// It runs Godot's parser and analyzer (ported, <see cref="GDScriptAnalyzer"/>) through the project's
/// <see cref="GDScriptCache"/> (<see cref="GodotProject.Analyze"/>): the errors and warnings are Godot's, with
/// <c>@warning_ignore</c> and the project's warning settings applied, and every expression has the type Godot's analyzer
/// reduces it to. <see cref="TypeOf"/> answers from it, and from <see cref="TreeTypes"/> only where the analyzer has no
/// type (a value only known at run time, such as a node path's node through the scenes).
/// </remarks>
internal sealed class ScriptAnalysis
{
    private Dictionary<SuiteNode, (ClassNode Class, FunctionNode? Function)>? _scopes;
    private Dictionary<Node, Node>? _parents;
    private readonly Lock _gate = new();

    private ScriptAnalysis(GodotProject project, string path, SourceText text, int? version, GDScriptAnalysis analysis)
    {
        Project = project;
        Path = path;
        Text = text;
        Version = version;
        Analysis = analysis;
        Parser = analysis.Parser;
        Tree = Parser.GetTree();
    }

    public GodotProject Project { get; }

    /// <summary>The file's full path.</summary>
    public string Path { get; }

    /// <summary>The file's <c>res://</c> path in its project.</summary>
    public string ResPath => Project.ToResPath(Path);

    public SourceText Text { get; }

    /// <summary>The open document's version this is of, or null for the file on disk.</summary>
    public int? Version { get; }

    /// <summary>Godot's analysis of the script: its tree with the type of every expression.</summary>
    public GDScriptAnalysis Analysis { get; }

    public GDScriptParser Parser { get; }

    /// <summary>The script's class: its members, inner classes and their bodies.</summary>
    public ClassNode? Tree { get; }

    /// <summary>The parser's and the analyzer's errors, as Godot reports them.</summary>
    public IReadOnlyList<ParserError> Errors => Parser.GetErrors();

    /// <summary>The parser's and the analyzer's warnings, as Godot reports them.</summary>
    public IReadOnlyList<GDScriptWarning> Warnings => Parser.GetWarnings();

    /// <summary>The script's global class name (<c>class_name</c>), or null.</summary>
    public string? ClassName => Tree?.Identifier?.Name is { Length: > 0 } name ? name : null;

    /// <summary>What the cursor is on, for an analysis made by <see cref="ForCompletion"/>.</summary>
    public CompletionContext CompletionContext => Parser.GetCompletionContext();

    public static ScriptAnalysis Analyze(GodotProject project, string path, SourceText text, int? version) =>
        new(project, path, text, version, project.Analyze(project.ToResPath(path), text.Text, forCompletion: false));

    /// <summary>
    /// The script parsed for completion at <paramref name="offset"/> and analyzed, as Godot's editor does (the cursor
    /// marked in the source): <see cref="CompletionContext"/> says what is being completed. Its offsets are the text's.
    /// </summary>
    public static ScriptAnalysis ForCompletion(GodotProject project, string path, SourceText text, int offset) =>
        new(project, path, text, null, project.Analyze(project.ToResPath(path), text.Text.Insert(Math.Clamp(offset, 0, text.Length), "￿"), forCompletion: true));

    /// <summary>
    /// The type of <paramref name="expression"/>, as far as it is known: the type Godot's analyzer reduced it to, else
    /// what the tree and the scenes state (<see cref="TreeTypes"/>: a node path's node, a variable only typed at run time).
    /// </summary>
    public GDType? TypeOf(ExpressionNode expression)
    {
        // A node path's node: Godot's analyzer knows only that it's a Node; the scenes the script is attached to say which.
        if (expression is GetNodeNode or CallNode { FunctionName: "get_node" or "get_node_or_null" } && new TreeTypes(this).TypeOf(expression) is { } sceneNode)
        {
            return sceneNode;
        }

        return TypeOf(expression.GetDatatype()) ?? new TreeTypes(this).TypeOf(expression);
    }

    /// <summary>The host's model of one of the analyzer's types, or null for a variant (or a type it doesn't model).</summary>
    public GDType? TypeOf(DataType type)
    {
        if (!type.IsSet())
        {
            return null;
        }

        var api = GodotApi.Load();
        switch (type.TypeKind)
        {
            case DataType.Kind.Builtin:
                return api.Find(Variant.GetTypeName(type.BuiltinType)) is { Kind: ClassKind.BuiltIn } builtin ? new EngineType(builtin, type.IsMetaType) : null;
            case DataType.Kind.Native:
                return api.Find(type.NativeType) is { Kind: ClassKind.Object } native ? new EngineType(native, type.IsMetaType) : null;
            case DataType.Kind.Class when type.ClassType is { } @class:
                return ScriptClass(type.ScriptPath, @class) is var (script, node) ? new ScriptType(script, node, type.IsMetaType) : null;
            case DataType.Kind.Script:
                if (type.ScriptType is GDScriptResource resource && resource.GetClass() is { } resourceClass
                    && ScriptClass(resource.ScriptPath, resourceClass) is var (resourceScript, resourceNode))
                {
                    return new ScriptType(resourceScript, resourceNode, type.IsMetaType);
                }

                return api.Find(type.NativeType) is { Kind: ClassKind.Object } scriptNative ? new EngineType(scriptNative, type.IsMetaType) : null;
            case DataType.Kind.Enum when !type.IsMetaType:
                return api.Find("int") is { } integer ? new EngineType(integer) : null;
            case DataType.Kind.Enum when type.ClassType is { } owner:
                return ScriptClass(type.ScriptPath, owner) is var (enumScript, enumClass)
                       && enumClass.Members.FirstOrDefault(m => m.Type == ClassNode.Member.MemberType.Enum && m.MEnum.Identifier?.Name == type.EnumType) is { } member
                    ? new ScriptEnumType(enumScript, member.MEnum)
                    : null;
            case DataType.Kind.Enum:
                var dot = type.NativeType.LastIndexOf('.');
                var engineEnum = (dot > 0 ? api.Find(type.NativeType[..dot])?.GetEnum(type.EnumType) : null) ?? api.GlobalScope.GetEnum(type.EnumType);
                return engineEnum is null ? null : new EngineEnumType(engineEnum);
            default:
                return null;
        }
    }

    // A class the analyzer names (from this script's tree or another script's in the cache), in the host's analysis of
    // its script.
    private (ScriptAnalysis Script, ClassNode Class)? ScriptClass(string scriptPath, ClassNode @class)
    {
        if (scriptPath.Length == 0)
        {
            var separator = @class.Fqcn.IndexOf("::", StringComparison.Ordinal);
            scriptPath = separator >= 0 ? @class.Fqcn[..separator] : @class.Fqcn;
        }

        var script = scriptPath.Length == 0 || scriptPath == ResPath ? this : Project.ScriptAt(scriptPath);
        if (script?.Tree is not { } tree)
        {
            return null;
        }

        if (@class.Outer is null)
        {
            return (script, tree);
        }

        var found = Syntax.Descendants(tree).Select(d => d.Node).OfType<ClassNode>()
            .FirstOrDefault(c => ReferenceEquals(c, @class) || (c.Fqcn.Length > 0 && c.Fqcn == @class.Fqcn));
        return found is null ? null : (script, found);
    }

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
}
