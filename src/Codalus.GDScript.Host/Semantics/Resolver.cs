using Codalus.GDScript.Api;
using Codalus.GDScript.Host.Project;

namespace Codalus.GDScript.Host.Semantics;

/// <summary>
/// Binds names as Godot's analyzer does, from the tree: a name in a block is a local, else a member of the class (and its
/// base classes, scripts then the engine's), else of the classes around it, else a global (a <c>class_name</c>, an
/// autoload, an engine singleton, class or built-in type, a global function, constant or enum). Members of a type, the
/// type a type name names, and a script class's base come from here too.
/// </summary>
internal sealed class Resolver(ScriptAnalysis script)
{
    private const int MaxDepth = 32;

    public static GodotApi Api => GodotApi.Load();

    public ScriptAnalysis Script { get; } = script;

    public GodotProject Project => Script.Project;

    // ------------------------------------------------------------------ names in scope

    /// <summary>What a plain name in an expression refers to (the identifier's block and position decide its locals).</summary>
    public Symbol? Lookup(IdentifierNode identifier)
    {
        var scope = identifier.Suite is { } suite ? Script.ScopeOf(suite) : null;
        var @class = scope?.Class ?? Script.ClassAt(identifier.StartOffset) ?? Script.Tree;
        return Lookup(identifier.Name, identifier.StartOffset, identifier.Suite, @class);
    }

    /// <summary>What <paramref name="name"/> refers to at <paramref name="offset"/> in <paramref name="suite"/> of <paramref name="class"/>.</summary>
    public Symbol? Lookup(string name, int offset, SuiteNode? suite, ClassNode? @class)
    {
        if (Local(name, offset, suite) is { } local)
        {
            return local;
        }

        for (var c = @class; c is not null; c = c.Outer)
        {
            if (MemberInHierarchy(new ScriptType(Script, c), name) is { } member)
            {
                return member;
            }
        }

        return Global(name);
    }

    /// <summary>A local of <paramref name="suite"/> or the blocks around it, declared before <paramref name="offset"/>.</summary>
    public Symbol? Local(string name, int offset, SuiteNode? suite)
    {
        for (var s = suite; s is not null; s = s.ParentBlock)
        {
            if (s.LocalsIndices.TryGetValue(name, out var index) && index < s.Locals.Count)
            {
                var local = s.Locals[index];
                Node? node = (Node?)local.Variable ?? (Node?)local.Constant ?? (Node?)local.Parameter ?? local.Bind;
                var declared = node switch
                {
                    AssignableNode a => a.Identifier?.StartOffset ?? a.StartOffset,
                    _ => node?.StartOffset ?? -1,
                };
                if (local.Type == SuiteNode.Local.LocalType.Parameter || declared < 0 || offset < 0 || declared <= offset)
                {
                    return LocalSymbol(local, node, s);
                }
            }

            if (s.ParentFunction is { } function && function.ParametersIndices.TryGetValue(name, out var parameter) && parameter < function.Parameters.Count
                && (s.ParentBlock is null || !ReferenceEquals(s.ParentBlock.ParentFunction, function)))
            {
                var p = function.Parameters[parameter];
                return new Symbol { Kind = SymbolKind.Parameter, Name = name, Script = Script, Node = p };
            }
        }

        return null;
    }

    /// <summary>Every local visible at <paramref name="offset"/> in <paramref name="suite"/> and the blocks around it (the nearest of each name).</summary>
    public IEnumerable<Symbol> LocalsInScope(int offset, SuiteNode? suite)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var s = suite; s is not null; s = s.ParentBlock)
        {
            foreach (var local in s.Locals)
            {
                if (local.Name.Length > 0 && Local(local.Name, offset, s) is { } symbol && seen.Add(local.Name))
                {
                    yield return symbol;
                }
            }

            if (s.ParentFunction is { } function)
            {
                foreach (var parameter in function.Parameters)
                {
                    if (parameter.Identifier is { } id && seen.Add(id.Name))
                    {
                        yield return new Symbol { Kind = SymbolKind.Parameter, Name = id.Name, Script = Script, Node = parameter };
                    }
                }
            }
        }
    }

    /// <summary>
    /// Every global name: the project's <c>class_name</c>s and autoloads, then the engine's singletons, classes, built-in
    /// types, global functions, constants and enums.
    /// </summary>
    public IEnumerable<Symbol> Globals()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!Project.IsLoose)
        {
            foreach (var name in Project.ClassNames().Keys)
            {
                if (Global(name) is { } symbol && seen.Add(name))
                {
                    yield return symbol;
                }
            }
        }

        foreach (var autoload in Project.Settings.Autoloads.Where(a => a.IsGlobal && seen.Add(a.Name)))
        {
            yield return new Symbol { Kind = SymbolKind.Autoload, Name = autoload.Name, Autoload = autoload, Project = Project };
        }

        foreach (var @class in Api.Classes.Where(c => !c.IsEditorOnly && c.Kind is ClassKind.Object or ClassKind.BuiltIn or ClassKind.Variant && seen.Add(c.Name)))
        {
            yield return new Symbol
            {
                Kind = @class.IsSingleton ? SymbolKind.Singleton : @class.Kind == ClassKind.Object ? SymbolKind.EngineClass : SymbolKind.BuiltInType,
                Name = @class.Name,
                Api = @class,
            };
        }

        foreach (var function in Api.GDScript.Methods.Concat(Api.GlobalScope.Methods).Where(m => seen.Add(m.Name)))
        {
            yield return new Symbol { Kind = SymbolKind.GlobalFunction, Name = function.Name, Api = function };
        }

        foreach (var constant in Api.GDScript.Constants.Concat(Api.GlobalScope.Constants).Where(k => k.Enum is null && seen.Add(k.Name)))
        {
            yield return new Symbol { Kind = SymbolKind.GlobalConstant, Name = constant.Name, Api = constant };
        }

        foreach (var @enum in Api.GlobalScope.Enums)
        {
            if (seen.Add(@enum.Name))
            {
                yield return new Symbol { Kind = SymbolKind.GlobalEnum, Name = @enum.Name, Api = @enum };
            }

            // Godot's global enums' values are global constants too (KEY_A, OK, MOUSE_BUTTON_LEFT).
            foreach (var value in @enum.Values.Where(v => seen.Add(v.Name)))
            {
                yield return new Symbol { Kind = SymbolKind.GlobalConstant, Name = value.Name, Api = value };
            }
        }
    }

    private Symbol LocalSymbol(SuiteNode.Local local, Node? node, SuiteNode suite)
    {
        var kind = local.Type switch
        {
            SuiteNode.Local.LocalType.Constant => SymbolKind.LocalConstant,
            SuiteNode.Local.LocalType.Parameter => SymbolKind.Parameter,
            SuiteNode.Local.LocalType.ForVariable => SymbolKind.Iterator,
            SuiteNode.Local.LocalType.PatternBind => SymbolKind.PatternBind,
            _ => SymbolKind.LocalVariable,
        };

        // A loop variable's symbol keeps its `for` (for its type), found as the statement whose variable it is.
        if (kind == SymbolKind.Iterator && node is IdentifierNode iterator && FindFor(suite, iterator) is { } @for)
        {
            return new Symbol { Kind = kind, Name = local.Name, Script = Script, Node = iterator, ForStatement = @for };
        }

        return new Symbol { Kind = kind, Name = local.Name, Script = Script, Node = node };
    }

    private static ForNode? FindFor(SuiteNode suite, IdentifierNode iterator)
    {
        for (var s = suite; s is not null; s = s.ParentBlock)
        {
            foreach (var statement in s.Statements)
            {
                if (statement is ForNode f && ReferenceEquals(f.Variable, iterator))
                {
                    return f;
                }
            }
        }

        return null;
    }

    /// <summary>A global name: a <c>class_name</c>, an autoload, an engine singleton, class or built-in type, a global function, constant or enum.</summary>
    public Symbol? Global(string name)
    {
        if (!Project.IsLoose && Project.ClassNameScript(name) is { } path && Project.Script(path) is { Tree: { } tree } script)
        {
            return new Symbol { Kind = SymbolKind.ScriptClass, Name = name, Script = script, Node = tree };
        }

        if (Project.Settings.Autoloads.FirstOrDefault(a => a.IsGlobal && a.Name == name) is { } autoload)
        {
            return new Symbol { Kind = SymbolKind.Autoload, Name = name, Autoload = autoload, Project = Project };
        }

        if (Api.FindSingleton(name) is { } singleton)
        {
            return new Symbol { Kind = SymbolKind.Singleton, Name = name, Api = singleton };
        }

        if (Api.Find(name) is { } @class && @class.Kind is ClassKind.Object or ClassKind.BuiltIn or ClassKind.Variant)
        {
            return new Symbol { Kind = @class.Kind == ClassKind.Object ? SymbolKind.EngineClass : SymbolKind.BuiltInType, Name = name, Api = @class };
        }

        if (Api.FindGlobalFunction(name) is { } function)
        {
            return new Symbol { Kind = SymbolKind.GlobalFunction, Name = name, Api = function };
        }

        if (Api.FindGlobalConstant(name) is { } constant)
        {
            return new Symbol { Kind = SymbolKind.GlobalConstant, Name = name, Api = constant };
        }

        return Api.FindGlobalEnum(name) is { } @enum ? new Symbol { Kind = SymbolKind.GlobalEnum, Name = name, Api = @enum } : null;
    }

    // ------------------------------------------------------------------ members

    /// <summary>A member of a value (or of the type itself, for a meta type) named <paramref name="name"/>.</summary>
    public Symbol? Member(GDType type, string name) => type switch
    {
        ScriptType s => MemberInHierarchy(s, name),
        EngineType e => EngineMember(e.Class, name),
        ScriptEnumType e => e.Enum.Values.FirstOrDefault(v => v.Identifier?.Name == name) is { } value
            ? new Symbol { Kind = SymbolKind.EnumValue, Name = name, Script = e.Script, Node = e.Enum, EnumValue = value, Owner = OwnerOf(e.Script, e.Enum) }
            : null,
        EngineEnumType e => e.Enum.Values.FirstOrDefault(v => v.Name == name) is { } value ? new Symbol { Kind = SymbolKind.EngineConstant, Name = name, Api = value } : null,
        _ => null,
    };

    /// <summary>Every member of a type, the nearest declaration of each name (a script's own, then its bases').</summary>
    public IEnumerable<Symbol> Members(GDType type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        switch (type)
        {
            case ScriptType s:
            {
                GDType? current = s;
                for (var depth = 0; current is not null && depth < MaxDepth; depth++)
                {
                    if (current is ScriptType st)
                    {
                        foreach (var member in OwnMembers(st.Script, st.Class).Where(m => seen.Add(m.Name)))
                        {
                            yield return member;
                        }

                        current = BaseOf(st.Script, st.Class);
                    }
                    else if (current is EngineType et)
                    {
                        foreach (var member in EngineMembers(et.Class).Where(m => seen.Add(m.Name)))
                        {
                            yield return member;
                        }

                        current = null;
                    }
                }

                break;
            }

            case EngineType e:
                foreach (var member in EngineMembers(e.Class).Where(m => seen.Add(m.Name)))
                {
                    yield return member;
                }

                break;
            case ScriptEnumType e:
                foreach (var value in e.Enum.Values.Where(v => v.Identifier is not null))
                {
                    yield return new Symbol { Kind = SymbolKind.EnumValue, Name = value.Identifier!.Name, Script = e.Script, Node = e.Enum, EnumValue = value, Owner = OwnerOf(e.Script, e.Enum) };
                }

                break;
            case EngineEnumType e:
                foreach (var value in e.Enum.Values)
                {
                    yield return new Symbol { Kind = SymbolKind.EngineConstant, Name = value.Name, Api = value };
                }

                break;
        }
    }

    /// <summary>A class's own members (not its bases').</summary>
    public static IEnumerable<Symbol> OwnMembers(ScriptAnalysis script, ClassNode @class)
    {
        foreach (var member in @class.Members)
        {
            if (MemberSymbol(script, @class, member) is { } symbol)
            {
                yield return symbol;
            }
        }
    }

    public static Symbol? MemberSymbol(ScriptAnalysis script, ClassNode @class, ClassNode.Member member)
    {
        var kind = member.Type switch
        {
            ClassNode.Member.MemberType.Class => SymbolKind.InnerClass,
            ClassNode.Member.MemberType.Constant => SymbolKind.Constant,
            ClassNode.Member.MemberType.Function => SymbolKind.Function,
            ClassNode.Member.MemberType.Signal => SymbolKind.Signal,
            ClassNode.Member.MemberType.Variable => SymbolKind.Variable,
            ClassNode.Member.MemberType.Enum => SymbolKind.Enum,
            ClassNode.Member.MemberType.EnumValue => SymbolKind.EnumValue,
            _ => (SymbolKind?)null,
        };
        if (kind is not { } k)
        {
            return null;
        }

        if (k == SymbolKind.EnumValue)
        {
            return member.EnumValue.Identifier is null ? null
                : new Symbol { Kind = k, Name = member.EnumValue.Identifier.Name, Script = script, Node = member.EnumValue.ParentEnum, EnumValue = member.EnumValue, Owner = @class };
        }

        var node = member.GetSourceNode();
        var name = k switch
        {
            SymbolKind.InnerClass => member.MClass.Identifier?.Name,
            SymbolKind.Constant => member.Constant.Identifier?.Name,
            SymbolKind.Function => member.Function.Identifier?.Name,
            SymbolKind.Signal => member.Signal.Identifier?.Name,
            SymbolKind.Variable => member.Variable.Identifier?.Name,
            SymbolKind.Enum => member.MEnum.Identifier?.Name,
            _ => null,
        };
        return name is null || node is null ? null : new Symbol { Kind = k, Name = name, Script = script, Node = node, Owner = @class };
    }

    /// <summary>A member of a script class or of a class it inherits (scripts, then the engine's).</summary>
    public Symbol? MemberInHierarchy(ScriptType type, string name)
    {
        GDType? current = type;
        for (var depth = 0; current is not null && depth < MaxDepth; depth++)
        {
            switch (current)
            {
                case ScriptType s:
                    if (s.Class.MembersIndices.TryGetValue(name, out var index) && index < s.Class.Members.Count
                        && MemberSymbol(s.Script, s.Class, s.Class.Members[index]) is { } member)
                    {
                        return member;
                    }

                    current = BaseOf(s.Script, s.Class);
                    break;
                case EngineType e:
                    return EngineMember(e.Class, name);
                default:
                    return null;
            }
        }

        return null;
    }

    public static Symbol? EngineMember(ClassInfo @class, string name)
    {
        if (@class.FindMethod(name) is { } method)
        {
            return new Symbol { Kind = SymbolKind.EngineMethod, Name = name, Api = method };
        }

        if (@class.FindProperty(name) is { } property)
        {
            return new Symbol { Kind = SymbolKind.EngineProperty, Name = name, Api = property };
        }

        if (@class.FindSignal(name) is { } signal)
        {
            return new Symbol { Kind = SymbolKind.EngineSignal, Name = name, Api = signal };
        }

        if (@class.FindConstant(name) is { } constant)
        {
            return new Symbol { Kind = SymbolKind.EngineConstant, Name = name, Api = constant };
        }

        if (@class.FindEnum(name) is { } @enum)
        {
            return new Symbol { Kind = SymbolKind.EngineEnum, Name = name, Api = @enum };
        }

        // An enum's values are the class's constants too (Input.MOUSE_MODE_VISIBLE).
        return @class.SelfAndBases().SelectMany(c => c.Enums).SelectMany(e => e.Values).FirstOrDefault(v => v.Name == name) is { } value
            ? new Symbol { Kind = SymbolKind.EngineConstant, Name = name, Api = value }
            : null;
    }

    public static IEnumerable<Symbol> EngineMembers(ClassInfo @class)
    {
        foreach (var c in @class.SelfAndBases())
        {
            foreach (var m in c.Methods)
            {
                yield return new Symbol { Kind = SymbolKind.EngineMethod, Name = m.Name, Api = m };
            }

            foreach (var p in c.Properties)
            {
                yield return new Symbol { Kind = SymbolKind.EngineProperty, Name = p.Name, Api = p };
            }

            foreach (var s in c.Signals)
            {
                yield return new Symbol { Kind = SymbolKind.EngineSignal, Name = s.Name, Api = s };
            }

            foreach (var k in c.Constants)
            {
                yield return new Symbol { Kind = SymbolKind.EngineConstant, Name = k.Name, Api = k };
            }

            foreach (var e in c.Enums)
            {
                yield return new Symbol { Kind = SymbolKind.EngineEnum, Name = e.Name, Api = e };
                foreach (var value in e.Values)
                {
                    yield return new Symbol { Kind = SymbolKind.EngineConstant, Name = value.Name, Api = value };
                }
            }
        }
    }

    private static ClassNode? OwnerOf(ScriptAnalysis script, EnumNode @enum)
    {
        if (script.Tree is null)
        {
            return null;
        }

        return Syntax.Descendants(script.Tree).Where(d => ReferenceEquals(d.Node, @enum)).Select(d => d.Parent as ClassNode).FirstOrDefault();
    }

    // ------------------------------------------------------------------ classes and types

    /// <summary>
    /// What a script class extends: a script (<c>extends "res://base.gd"</c>, a <c>class_name</c>, an inner class) or an
    /// engine class; <c>RefCounted</c> when it says nothing.
    /// </summary>
    public GDType? BaseOf(ScriptAnalysis script, ClassNode @class)
    {
        GDType? current;
        var chain = @class.Extends;
        var next = 0;
        if (@class.ExtendsPath.Length > 0)
        {
            if (ResolvePath(script, @class.ExtendsPath) is not { Tree: { } tree } based || ReferenceEquals(based, script) && ReferenceEquals(tree, @class))
            {
                return null;
            }

            current = new ScriptType(based, tree);
        }
        else if (chain.Count == 0)
        {
            return Api.Find("RefCounted") is { } refCounted ? new EngineType(refCounted) : null;
        }
        else
        {
            current = TypeName(script, chain[0].Name, @class.Outer ?? @class, skip: @class) switch
            {
                ScriptType s => new ScriptType(s.Script, s.Class),
                EngineType e => new EngineType(e.Class),
                var other => other,
            };
            next = 1;
        }

        for (; next < chain.Count && current is ScriptType s; next++)
        {
            current = InnerClass(s.Script, s.Class, chain[next].Name) is { } inner ? new ScriptType(s.Script, inner) : null;
        }

        return current is ScriptType self && ReferenceEquals(self.Class, @class) ? null : current;
    }

    /// <summary>
    /// The type a type name names where <paramref name="context"/> is: an inner class of it or of the classes around it,
    /// a <c>class_name</c>, an engine class or built-in type (as types, <see cref="GDType.IsMeta"/>), or a script enum.
    /// </summary>
    public GDType? TypeName(ScriptAnalysis script, string name, ClassNode? context, ClassNode? skip = null)
    {
        for (var c = context; c is not null; c = c.Outer)
        {
            if (InnerClass(script, c, name) is { } inner && !ReferenceEquals(inner, skip))
            {
                return new ScriptType(script, inner, IsMeta: true);
            }

            if (c.MembersIndices.TryGetValue(name, out var index) && index < c.Members.Count && c.Members[index].Type == ClassNode.Member.MemberType.Enum)
            {
                return new ScriptEnumType(script, c.Members[index].MEnum);
            }

            if (c.MembersIndices.TryGetValue(name, out var constantIndex) && constantIndex < c.Members.Count
                && c.Members[constantIndex].Type == ClassNode.Member.MemberType.Constant && c.Members[constantIndex].Constant.Initializer is { } initializer
                && script.TypeOf(initializer) is ScriptType { IsMeta: true } preloaded)
            {
                return preloaded; // const Weapon = preload("res://weapon.gd")
            }
        }

        if (script.ClassName == name && script.Tree is { } own && !ReferenceEquals(own, skip))
        {
            return new ScriptType(script, own, IsMeta: true);
        }

        if (!script.Project.IsLoose && script.Project.ClassNameScript(name) is { } path && script.Project.Script(path) is { Tree: { } tree } global)
        {
            return new ScriptType(global, tree, IsMeta: true);
        }

        return Api.Find(name) is { Kind: ClassKind.Object or ClassKind.BuiltIn or ClassKind.Variant } engine ? new EngineType(engine, IsMeta: true) : null;
    }

    /// <summary>The value type a type annotation names (<c>var x: Node2D</c>, <c>-> Array[int]</c>, <c>: Weapon.Kind</c>).</summary>
    public GDType? TypeOf(ScriptAnalysis script, TypeNode type, ClassNode? context)
    {
        if (type.TypeChain.Count == 0)
        {
            return null;
        }

        var current = TypeName(script, type.TypeChain[0].Name, context);
        for (var i = 1; i < type.TypeChain.Count && current is not null; i++)
        {
            var name = type.TypeChain[i].Name;
            current = current switch
            {
                ScriptType s when InnerClass(s.Script, s.Class, name) is { } inner => new ScriptType(s.Script, inner, IsMeta: true),
                ScriptType s when s.Class.MembersIndices.TryGetValue(name, out var index) && s.Class.Members[index].Type == ClassNode.Member.MemberType.Enum
                    => new ScriptEnumType(s.Script, s.Class.Members[index].MEnum),
                EngineType e when e.Class.FindEnum(name) is { } @enum => new EngineEnumType(@enum),
                _ => null,
            };
        }

        return current switch
        {
            ScriptType s => new ScriptType(s.Script, s.Class),
            EngineType e => new EngineType(e.Class),
            ScriptEnumType or EngineEnumType => Api.Find("int") is { } @int ? new EngineType(@int) : null,
            _ => null,
        };
    }

    /// <summary>The value type an engine type names (<c>Node</c>, <c>Array[Node]</c> → <c>Array</c>, an enum → <c>int</c>).</summary>
    public static GDType? FromApi(ApiType? type)
    {
        if (type is null || type.IsVoid || type.IsVariant || type.Kind == ApiTypeKind.NativePointer)
        {
            return null;
        }

        return Api.Find(type.Name) is { } @class ? new EngineType(@class) : null;
    }

    public static ClassNode? InnerClass(ScriptAnalysis script, ClassNode @class, string name) =>
        @class.MembersIndices.TryGetValue(name, out var index) && index < @class.Members.Count && @class.Members[index].Type == ClassNode.Member.MemberType.Class
            ? @class.Members[index].MClass
            : null;

    /// <summary>A script a path names: <c>res://</c>, <c>uid://</c>, or relative to <paramref name="from"/>'s folder.</summary>
    public static ScriptAnalysis? ResolvePath(ScriptAnalysis from, string path)
    {
        if (path.StartsWith("res://", StringComparison.Ordinal) || path.StartsWith("uid://", StringComparison.Ordinal))
        {
            return from.Project.ScriptAt(path);
        }

        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(from.Path)!, path));
        return full.EndsWith(".gd", StringComparison.OrdinalIgnoreCase) ? from.Project.Script(full) : null;
    }

    /// <summary>The engine class a value of <paramref name="type"/> is an instance of, through its scripts' bases.</summary>
    public ClassInfo? NativeClass(GDType? type)
    {
        for (var depth = 0; type is not null && depth < MaxDepth; depth++)
        {
            switch (type)
            {
                case EngineType e:
                    return e.Class;
                case ScriptType s:
                    type = BaseOf(s.Script, s.Class);
                    break;
                default:
                    return null;
            }
        }

        return null;
    }

    /// <summary>Whether a value of <paramref name="type"/> is a <paramref name="baseClass"/> (an engine class).</summary>
    public bool IsA(GDType? type, string baseClass) => NativeClass(type)?.IsSubclassOf(baseClass) ?? false;
}
