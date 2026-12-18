using Codalus.GDScript.Api;

namespace Codalus.GDScript;

/// <summary>What a name in a script stands for.</summary>
public enum GDScriptSymbolKind
{
    /// <summary>A local variable (<c>var</c> in a function).</summary>
    LocalVariable,

    /// <summary>A local constant.</summary>
    LocalConstant,

    /// <summary>A function's or lambda's parameter.</summary>
    Parameter,

    /// <summary>A <c>for</c> loop's variable.</summary>
    ForVariable,

    /// <summary>A <c>match</c> pattern's bind (<c>var x</c>).</summary>
    PatternBind,

    /// <summary>A script class's variable (static or not).</summary>
    MemberVariable,

    /// <summary>A script class's constant.</summary>
    MemberConstant,

    /// <summary>A script class's function.</summary>
    MemberFunction,

    /// <summary>A script class's signal.</summary>
    MemberSignal,

    /// <summary>A script class's named enum.</summary>
    Enum,

    /// <summary>A value of a script class's enum.</summary>
    EnumValue,

    /// <summary>An inner class.</summary>
    InnerClass,

    /// <summary>A script's main class (a <c>class_name</c>, a preloaded script, the script itself).</summary>
    ScriptClass,

    /// <summary>An autoload singleton.</summary>
    Autoload,

    /// <summary>An engine class.</summary>
    NativeClass,

    /// <summary>An engine class's method.</summary>
    NativeMethod,

    /// <summary>An engine class's property.</summary>
    NativeProperty,

    /// <summary>An engine class's signal.</summary>
    NativeSignal,

    /// <summary>An engine class's constant (an enum value included).</summary>
    NativeConstant,

    /// <summary>An engine class's enum.</summary>
    NativeEnum,

    /// <summary>A built-in type (<c>Vector2</c>, <c>int</c>).</summary>
    BuiltinType,

    /// <summary>A built-in type's member (<c>Vector2.x</c>), method, constant or enum.</summary>
    BuiltinMember,

    /// <summary>A global constant or enum value (<c>KEY_A</c>, <c>PI</c>).</summary>
    GlobalConstant,

    /// <summary>A global enum (<c>Key</c>).</summary>
    GlobalEnum,

    /// <summary>A utility function (<c>print</c>, <c>len</c>).</summary>
    UtilityFunction,
}

/// <summary>
/// A name's meaning: its kind, type and where it's declared, either in a script (<see cref="Declaration"/> in the file
/// <see cref="ScriptPath"/>) or in the engine (<see cref="EngineMember"/> of <see cref="EngineClass"/> in Godot's class
/// reference).
/// </summary>
/// <param name="Kind">What the name stands for.</param>
/// <param name="Name">The name.</param>
/// <param name="Type">Its type: a value's type, or a meta type for a class or an enum.</param>
/// <param name="Declaration">The node that declares it in a script, or null for an engine name.</param>
/// <param name="ScriptPath">The file that declares it (a <c>res://</c> path), or "".</param>
/// <param name="DeclaringClass">The script class that declares a member, or null.</param>
/// <param name="EngineClass">The engine class (or built-in type, or <c>@GlobalScope</c>) that declares an engine name.</param>
/// <param name="EngineMember">The engine member: an <see cref="ApiMethod"/>, <see cref="ApiProperty"/>,
/// <see cref="ApiSignal"/>, <see cref="ApiConstant"/>, <see cref="ApiEnumeration"/> or the class itself.</param>
/// <param name="IsStatic">Whether it's reachable from the class rather than an instance.</param>
public sealed record GDScriptSymbol(
    GDScriptSymbolKind Kind,
    string Name,
    DataType Type,
    Node? Declaration = null,
    string ScriptPath = "",
    ClassNode? DeclaringClass = null,
    ClassInfo? EngineClass = null,
    ApiMember? EngineMember = null,
    bool IsStatic = false);

/// <summary>
/// A script, parsed and analyzed (see <see cref="GDScriptCache.Analyze"/>): its tree with every expression's type, its
/// errors and warnings as Godot reports them, and the queries an editor asks (the type and symbol at an offset, a type's
/// members).
/// </summary>
public sealed class GDScriptAnalysis
{
    private Dictionary<Node, Node>? _parents;

    internal GDScriptAnalysis(GDScriptCache cache, GDScriptParser parser, GDScriptAnalyzer analyzer)
    {
        Cache = cache;
        Parser = parser;
        Analyzer = analyzer;
    }

    /// <summary>The project's cache the script was analyzed in.</summary>
    public GDScriptCache Cache { get; }

    /// <summary>The script's parser (its tree, errors and warnings).</summary>
    public GDScriptParser Parser { get; }

    /// <summary>The script's analyzer.</summary>
    public GDScriptAnalyzer Analyzer { get; }

    /// <summary>The script's path.</summary>
    public string Path => Parser.ScriptPath;

    /// <summary>The script's main class, or null when nothing parsed.</summary>
    public ClassNode? Tree => Parser.GetTree();

    /// <summary>The parser's and analyzer's errors, in the order Godot reports them.</summary>
    public IReadOnlyList<ParserError> Errors => Parser.GetErrors();

    /// <summary>The warnings Godot gives the script (with <c>@warning_ignore</c> and the warning settings applied).</summary>
    public IReadOnlyList<GDScriptWarning> Warnings => Parser.GetWarnings();

    /// <summary>The 1-based lines that use values whose type is only known at run time (Godot's unsafe lines).</summary>
    public IReadOnlySet<int> UnsafeLines => Parser.GetUnsafeLines();

    private GodotApiEnvironment Environment => Analyzer.Environment;

    // ---- Nodes ----

    /// <summary>The innermost node at a UTF-16 offset, or null outside the tree.</summary>
    public Node? FindNodeAt(int offset) => Tree is { } tree ? GDScriptTree.PathAt(tree, offset)[^1] : null;

    /// <summary>The innermost expression at a UTF-16 offset, or null.</summary>
    public ExpressionNode? FindExpressionAt(int offset) =>
        Tree is { } tree ? GDScriptTree.PathAt(tree, offset).OfType<ExpressionNode>().LastOrDefault() : null;

    /// <summary>
    /// The type of the innermost expression at a UTF-16 offset that has one (what a hover shows), or null. A name the
    /// analyzer doesn't type by itself (a called function's or constructor's name) gives the type of the expression
    /// around it (the call's result). A declaration's name has no type here: its symbol has (<see cref="ResolveSymbolAt"/>).
    /// </summary>
    public DataType? GetTypeAt(int offset)
    {
        if (Tree == null)
        {
            return null;
        }
        var path = GDScriptTree.PathAt(Tree, offset);
        for (var i = path.Count - 1; i >= 0; i--)
        {
            if (path[i] is ExpressionNode expression && expression.GetDatatype() is { } type && type.IsSet())
            {
                return type;
            }
        }
        return null;
    }

    /// <summary>A node's parent in this script's tree, or null for the main class.</summary>
    public Node? GetParent(Node node)
    {
        if (_parents == null)
        {
            _parents = new Dictionary<Node, Node>(ReferenceEqualityComparer.Instance);
            if (Tree != null)
            {
                foreach (var parent in GDScriptTree.Descendants(Tree))
                {
                    foreach (var child in GDScriptTree.Children(parent))
                    {
                        _parents.TryAdd(child, parent);
                    }
                }
            }
        }
        return _parents.GetValueOrDefault(node);
    }

    /// <summary>The script class a node is in.</summary>
    public ClassNode? GetEnclosingClass(Node node)
    {
        for (var n = GetParent(node); n != null; n = GetParent(n))
        {
            if (n is ClassNode c)
            {
                return c;
            }
        }
        return node as ClassNode;
    }

    // ---- Symbols ----

    /// <summary>What the identifier at a UTF-16 offset stands for, or null.</summary>
    public GDScriptSymbol? ResolveSymbolAt(int offset)
    {
        if (Tree == null)
        {
            return null;
        }
        var path = GDScriptTree.PathAt(Tree, offset);
        return path[^1] is IdentifierNode identifier ? ResolveSymbol(identifier) : null;
    }

    /// <summary>What an identifier of this script stands for: the declaration it uses, or the one it is.</summary>
    public GDScriptSymbol? ResolveSymbol(IdentifierNode identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        var parent = GetParent(identifier);
        var @class = GetEnclosingClass(identifier) ?? Tree;

        // The identifier that declares something.
        if (parent != null && DeclaredSymbol(parent, identifier, @class) is { } declared)
        {
            return declared;
        }

        // A member reached through a base (`a.b`): look the name up on the base's type.
        if (parent is SubscriptNode { IsAttribute: true } subscript && ReferenceEquals(subscript.Attribute, identifier) && subscript.Base != null)
        {
            var baseType = subscript.Base.GetDatatype();
            return FindMember(baseType, identifier.Name, baseType.IsMetaType);
        }

        // A type's name (`var a: B.C`): each part names a class, an enum or a type in the previous one.
        if (parent is TypeNode typeNode)
        {
            var index = typeNode.TypeChain.IndexOf(identifier);
            if (index > 0)
            {
                return FindMember(typeNode.TypeChain[index - 1].GetDatatype(), identifier.Name, true);
            }
        }

        switch (identifier.Source)
        {
            case IdentifierNode.IdentifierSource.FunctionParameter when identifier.ParameterSource != null:
                return new(GDScriptSymbolKind.Parameter, identifier.Name, identifier.ParameterSource.GetDatatype(), identifier.ParameterSource, Path);
            case IdentifierNode.IdentifierSource.LocalVariable when identifier.VariableSource != null:
                return new(GDScriptSymbolKind.LocalVariable, identifier.Name, identifier.VariableSource.GetDatatype(), identifier.VariableSource, Path);
            case IdentifierNode.IdentifierSource.LocalConstant when identifier.ConstantSource != null:
                return new(GDScriptSymbolKind.LocalConstant, identifier.Name, identifier.ConstantSource.GetDatatype(), identifier.ConstantSource, Path);
            case IdentifierNode.IdentifierSource.LocalIterator when identifier.BindSource != null:
                return new(GDScriptSymbolKind.ForVariable, identifier.Name, identifier.BindSource.GetDatatype(), identifier.BindSource, Path);
            case IdentifierNode.IdentifierSource.LocalBind when identifier.BindSource != null:
                return new(GDScriptSymbolKind.PatternBind, identifier.Name, identifier.BindSource.GetDatatype(), identifier.BindSource, Path);
        }

        // A name in the class's scope: the class's members up the chain and the enclosing classes, then the globals.
        if (@class != null)
        {
            for (var scope = @class; scope != null; scope = scope.Outer)
            {
                var scopeType = scope.GetDatatype();
                scopeType.IsMetaType = scope != @class;
                if (FindMember(scopeType, identifier.Name, scope != @class) is { } member)
                {
                    return member;
                }
                if (scope.Identifier?.Name == identifier.Name)
                {
                    return ClassSymbol(scope);
                }
            }
        }

        return FindGlobal(identifier.Name, identifier.GetDatatype());
    }

    private GDScriptSymbol? DeclaredSymbol(Node parent, IdentifierNode identifier, ClassNode? @class)
    {
        var isMember = parent is not null && @class != null && @class.Members.Any(m => ReferenceEquals(m.GetSourceNode(), parent));
        switch (parent)
        {
            case VariableNode v when ReferenceEquals(v.Identifier, identifier):
                return new(isMember ? GDScriptSymbolKind.MemberVariable : GDScriptSymbolKind.LocalVariable, identifier.Name, v.GetDatatype(), v, Path, isMember ? @class : null, IsStatic: v.IsStatic);
            case ConstantNode c when ReferenceEquals(c.Identifier, identifier):
                return new(isMember ? GDScriptSymbolKind.MemberConstant : GDScriptSymbolKind.LocalConstant, identifier.Name, c.GetDatatype(), c, Path, isMember ? @class : null, IsStatic: true);
            case ParameterNode p when ReferenceEquals(p.Identifier, identifier):
                return new(GDScriptSymbolKind.Parameter, identifier.Name, p.GetDatatype(), p, Path);
            case FunctionNode f when ReferenceEquals(f.Identifier, identifier):
                return new(GDScriptSymbolKind.MemberFunction, identifier.Name, f.GetDatatype(), f, Path, @class, IsStatic: f.IsStatic);
            case SignalNode s when ReferenceEquals(s.Identifier, identifier):
                return new(GDScriptSymbolKind.MemberSignal, identifier.Name, s.GetDatatype(), s, Path, @class);
            case ClassNode c when ReferenceEquals(c.Identifier, identifier):
                return ClassSymbol(c);
            case EnumNode e when ReferenceEquals(e.Identifier, identifier):
                return new(GDScriptSymbolKind.Enum, identifier.Name, e.GetDatatype(), e, Path, @class, IsStatic: true);
            case EnumNode e when e.Values.Any(v => ReferenceEquals(v.Identifier, identifier)):
                return new(GDScriptSymbolKind.EnumValue, identifier.Name, identifier.GetDatatype(), e, Path, @class, IsStatic: true);
            case ClassNode c when c.Members.Any(m => m.Type == ClassNode.Member.MemberType.EnumValue && ReferenceEquals(m.EnumValue.Identifier, identifier)):
                return new(GDScriptSymbolKind.EnumValue, identifier.Name, identifier.GetDatatype(), identifier, Path, c, IsStatic: true);
            case ForNode f when ReferenceEquals(f.Variable, identifier):
                return new(GDScriptSymbolKind.ForVariable, identifier.Name, identifier.GetDatatype(), identifier, Path);
            case PatternNode { Pattern: PatternNode.PatternType.Bind } p when ReferenceEquals(p.Bind, identifier):
                return new(GDScriptSymbolKind.PatternBind, identifier.Name, identifier.GetDatatype(), identifier, Path);
            default:
                return null;
        }
    }

    private GDScriptSymbol ClassSymbol(ClassNode @class)
    {
        var type = @class.GetDatatype();
        var path = type.ScriptPath.Length > 0 ? type.ScriptPath : Path;
        return @class.Outer == null
            ? new(GDScriptSymbolKind.ScriptClass, @class.Identifier?.Name ?? GodotString.GetFile(path), type, @class, path, IsStatic: true)
            : new(GDScriptSymbolKind.InnerClass, @class.Identifier?.Name ?? "", type, @class, path, @class.Outer, IsStatic: true);
    }

    /// <summary>A name outside every class: a global class, an autoload, an engine class or type, a global.</summary>
    public GDScriptSymbol? FindGlobal(string name, DataType? type = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var env = Environment;
        type ??= new DataType();
        var builtin = GDScriptParser.GetBuiltinType(name);
        if (builtin < VariantType.VariantMax)
        {
            return new(GDScriptSymbolKind.BuiltinType, name, type, EngineClass: env.Api.Find(name));
        }
        if (env.ClassExists(name))
        {
            var info = env.Api.Find(name);
            return new(GDScriptSymbolKind.NativeClass, name, type, EngineClass: info, EngineMember: info, IsStatic: true);
        }
        if (env.Project.FindGlobalClass(name) is { } global)
        {
            var @class = ClassOfScript(global.Path);
            return new(GDScriptSymbolKind.ScriptClass, name, @class?.GetDatatype() ?? type, @class, global.Path, IsStatic: true);
        }
        if (env.GetAutoload(name) is { IsSingleton: true } autoload)
        {
            var scriptPath = env.GetResourceType(autoload.Path) == "PackedScene" ? env.Project.GetSceneRootScript(autoload.Path) ?? "" : autoload.Path;
            return new(GDScriptSymbolKind.Autoload, name, type, ClassOfScript(scriptPath), scriptPath);
        }
        if (env.Api.GlobalScope.GetConstant(name) is { } constant)
        {
            return new(GDScriptSymbolKind.GlobalConstant, name, type, EngineClass: env.Api.GlobalScope, EngineMember: constant, IsStatic: true);
        }
        if (env.HasLanguageConstant(name))
        {
            return new(GDScriptSymbolKind.GlobalConstant, name, type, EngineClass: env.Api.GDScript, EngineMember: env.Api.GDScript.GetConstant(name), IsStatic: true);
        }
        if (env.Api.GlobalScope.GetEnum(name) is { } globalEnum)
        {
            return new(GDScriptSymbolKind.GlobalEnum, name, type, EngineClass: env.Api.GlobalScope, EngineMember: globalEnum, IsStatic: true);
        }
        if (env.GDScriptFunctionExists(name) || name is "preload" or "assert")
        {
            return new(GDScriptSymbolKind.UtilityFunction, name, type, EngineClass: env.Api.GDScript, EngineMember: env.Api.GDScript.GetMethod(name), IsStatic: true);
        }
        if (env.HasUtilityFunction(name))
        {
            return new(GDScriptSymbolKind.UtilityFunction, name, type, EngineClass: env.Api.GlobalScope, EngineMember: env.Api.GlobalScope.GetMethod(name), IsStatic: true);
        }
        return null;
    }

    private ClassNode? ClassOfScript(string path)
    {
        if (path.Length == 0)
        {
            return null;
        }
        if (path == Path)
        {
            return Tree;
        }
        return Cache.GetParser(path, GDScriptParserRef.Status.InheritanceSolved, out _, Path)?.GetParser().GetTree();
    }

    // ---- Members ----

    /// <summary>A member of a type by name (see <see cref="GetMembers"/>), or null.</summary>
    public GDScriptSymbol? FindMember(DataType type, string name, bool staticOnly = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        return GetMembers(type, staticOnly).FirstOrDefault(m => m.Name == name);
    }

    /// <summary>
    /// The members visible on a value of <paramref name="type"/> (or, for a meta type, on the class or enum itself), for
    /// completion: the script classes' members up the inheritance chain (nearest first), then the engine class's and its
    /// bases', or a built-in type's, or an enum's values. With <paramref name="staticOnly"/> (a class name before the
    /// dot), only what the class itself has: constants, enums, inner classes, static variables and functions, and
    /// <c>new</c>.
    /// </summary>
    public IReadOnlyList<GDScriptSymbol> GetMembers(DataType type, bool staticOnly = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        var result = new List<GDScriptSymbol>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        void Add(GDScriptSymbol symbol)
        {
            if ((!staticOnly || symbol.IsStatic) && names.Add(symbol.Name))
            {
                result.Add(symbol);
            }
        }

        switch (type.TypeKind)
        {
            case DataType.Kind.Enum:
                if (type.IsMetaType)
                {
                    foreach (var (name, _) in type.EnumValues)
                    {
                        var valueType = type.Copy();
                        valueType.IsMetaType = false;
                        valueType.BuiltinType = VariantType.Int;
                        Add(new(GDScriptSymbolKind.EnumValue, name, valueType, type.ClassType, type.ScriptPath, type.ClassType, IsStatic: true));
                    }
                }
                return result;
            case DataType.Kind.Builtin:
                AddBuiltinMembers(type, staticOnly || type.IsMetaType, Add);
                return result;
            case DataType.Kind.Class:
            case DataType.Kind.Script:
            case DataType.Kind.Native:
                break;
            default:
                return result;
        }

        var native = type.NativeType;
        var @class = type.ClassType ?? (type.ScriptType as GDScriptResource)?.GetClass(GDScriptParserRef.Status.InterfaceSolved);
        var seen = new HashSet<ClassNode>(ReferenceEqualityComparer.Instance);
        while (@class != null && seen.Add(@class))
        {
            var classType = @class.GetDatatype();
            var path = classType.ScriptPath;
            foreach (var member in @class.Members)
            {
                if (MemberSymbol(member, @class, path) is { } symbol)
                {
                    Add(symbol);
                }
            }
            native = @class.BaseType.NativeType is { Length: > 0 } baseNative ? baseNative : native;
            @class = @class.BaseType.TypeKind switch
            {
                DataType.Kind.Class => @class.BaseType.ClassType,
                DataType.Kind.Script => (@class.BaseType.ScriptType as GDScriptResource)?.GetClass(GDScriptParserRef.Status.InterfaceSolved),
                _ => null,
            };
        }

        if (staticOnly)
        {
            var instance = type.Copy();
            instance.IsMetaType = false;
            Add(new(GDScriptSymbolKind.MemberFunction, "new", instance, IsStatic: true));
        }

        AddEngineMembers(native, Add);
        return result;
    }

    private static GDScriptSymbol? MemberSymbol(ClassNode.Member member, ClassNode @class, string path) => member.Type switch
    {
        ClassNode.Member.MemberType.Variable => new(GDScriptSymbolKind.MemberVariable, member.GetName(), member.GetDatatype(), member.Variable, path, @class, IsStatic: member.Variable.IsStatic),
        ClassNode.Member.MemberType.Constant => new(GDScriptSymbolKind.MemberConstant, member.GetName(), member.GetDatatype(), member.Constant, path, @class, IsStatic: true),
        ClassNode.Member.MemberType.Function => new(GDScriptSymbolKind.MemberFunction, member.GetName(), member.GetDatatype(), member.Function, path, @class, IsStatic: member.Function.IsStatic),
        ClassNode.Member.MemberType.Signal => new(GDScriptSymbolKind.MemberSignal, member.GetName(), member.GetDatatype(), member.Signal, path, @class),
        ClassNode.Member.MemberType.Enum => new(GDScriptSymbolKind.Enum, member.GetName(), member.GetDatatype(), member.MEnum, path, @class, IsStatic: true),
        ClassNode.Member.MemberType.EnumValue => new(GDScriptSymbolKind.EnumValue, member.GetName(), member.EnumValue.Identifier?.GetDatatype() ?? new DataType(), member.EnumValue.Identifier, path, @class, IsStatic: true),
        ClassNode.Member.MemberType.Class => new(GDScriptSymbolKind.InnerClass, member.GetName(), member.GetDatatype(), member.MClass, path, @class, IsStatic: true),
        _ => null,
    };

    private void AddEngineMembers(string native, Action<GDScriptSymbol> add)
    {
        var env = Environment;
        if (env.Api.Find(native) is not { Kind: ClassKind.Object } info)
        {
            return;
        }
        var isSingleton = info.IsSingleton;
        foreach (var c in info.SelfAndBases())
        {
            foreach (var p in c.Properties)
            {
                if (env.GetPropertyInfo(c.Name, p.Name) is { } property)
                {
                    add(new(GDScriptSymbolKind.NativeProperty, p.Name, Analyzer.TypeOfProperty(property, p.IsReadOnly), EngineClass: c, EngineMember: p, IsStatic: isSingleton));
                }
            }
            foreach (var m in c.Methods)
            {
                if (env.GetMethodInfo(c.Name, m.Name) is { } method)
                {
                    add(new(GDScriptSymbolKind.NativeMethod, m.Name, GDScriptAnalyzer.TypeOfMethod(method), EngineClass: c, EngineMember: m, IsStatic: m.IsStatic || isSingleton));
                }
            }
            foreach (var s in c.Signals)
            {
                if (env.GetSignal(c.Name, s.Name) is { } signal)
                {
                    add(new(GDScriptSymbolKind.NativeSignal, s.Name, GDScriptAnalyzer.TypeOfSignal(signal), EngineClass: c, EngineMember: s, IsStatic: isSingleton));
                }
            }
            foreach (var e in c.Enums)
            {
                add(new(GDScriptSymbolKind.NativeEnum, e.Name, Analyzer.TypeOfNativeEnum(e.Name, c.Name, true), EngineClass: c, EngineMember: e, IsStatic: true));
            }
            foreach (var k in c.Constants)
            {
                var type = k.Enum != null ? Analyzer.TypeOfNativeEnum(k.Enum.Name, c.Name, false) : new DataType { TypeKind = DataType.Kind.Builtin, BuiltinType = VariantType.Int, Source = DataType.TypeSource.AnnotatedExplicit, IsConstant = true };
                add(new(GDScriptSymbolKind.NativeConstant, k.Name, type, EngineClass: c, EngineMember: k, IsStatic: true));
            }
        }
    }

    private void AddBuiltinMembers(DataType type, bool staticOnly, Action<GDScriptSymbol> add)
    {
        var env = Environment;
        var info = env.Api.Find(Variant.GetTypeName(type.BuiltinType));
        if (info == null)
        {
            return;
        }
        if (!staticOnly)
        {
            foreach (var p in info.Properties)
            {
                if (env.GetBuiltinMember(type.BuiltinType, p.Name) is { } property)
                {
                    add(new(GDScriptSymbolKind.BuiltinMember, p.Name, Analyzer.TypeOfProperty(property, false), EngineClass: info, EngineMember: p));
                }
            }
        }
        foreach (var m in info.Methods)
        {
            if (env.GetBuiltinMethodInfo(type.BuiltinType, m.Name) is { } method)
            {
                add(new(GDScriptSymbolKind.BuiltinMember, m.Name, GDScriptAnalyzer.TypeOfMethod(method), EngineClass: info, EngineMember: m, IsStatic: m.IsStatic));
            }
        }
        foreach (var k in info.Constants.Where(k => env.HasBuiltinConstant(type.BuiltinType, k.Name)))
        {
            add(new(GDScriptSymbolKind.BuiltinMember, k.Name, Analyzer.TypeOfConstant(env.GetBuiltinConstantValue(type.BuiltinType, k.Name)), EngineClass: info, EngineMember: k, IsStatic: true));
        }
        foreach (var e in info.Enums)
        {
            add(new(GDScriptSymbolKind.BuiltinMember, e.Name, Analyzer.TypeOfBuiltinEnum(e.Name, type.BuiltinType), EngineClass: info, EngineMember: e, IsStatic: true));
        }
    }
}
